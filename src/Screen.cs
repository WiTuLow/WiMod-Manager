using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Steamworks;
using UnityEngine.SceneManagement;

namespace WiModManager
{
    /// <summary>The menu itself: fills the layout from WiModManager.xaml and handles its buttons.</summary>
    sealed class Screen
    {
        const float RowHeight = 28f;
        static Screen _open;
        static bool _restoring; // the backup profile was loaded and can go once applied

        readonly ModMenuView _view;
        readonly object _original;
        readonly HorizontalAlignment _oldH;
        readonly VerticalAlignment _oldV;
        readonly FrameworkElement _root;
        readonly Mods _mods;
        readonly Sync _sync;

        SearchDirectory _selected;
        string _filter = "All";
        string _deleteProfile; // profile waiting for a second click to delete
        int _needsKnown;
        int _page; // 0 in use, 1 all mods, 2 friends
        bool _dirty = true, _copied;
        string _copiedProfile; // profile whose code was copied last
        string _pasteError, _checkedCode;
        float _nextFriends;
        List<Friend> _friends = new List<Friend>();
        string _sharedCode;

        SearchDirectory _drag;
        int _dragTo = -1;
        List<Border> _activeRows = new List<Border>();

        // ---- opening and closing

        internal static void Open(ModMenuView view)
        {
            Close();
            Needs.Retry();
            Screen s = new Screen(view);
            s.Refresh();
            view.Content = s._root;
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.VerticalAlignment = VerticalAlignment.Stretch;
            _open = s;
            Runner r = Runner.Instance;
        }

        void ShowOriginal()
        {
            object o = _original;
            ModMenuView v = _view;
            Close();
            v.HorizontalAlignment = _oldH;
            v.VerticalAlignment = _oldV;
            v.Content = o;
        }

        /// <summary>After an unexpected error: the game's own menu, instead of one that no longer responds.</summary>
        internal static void GiveUp()
        {
            Screen s = _open;
            if (s == null) return;
            try { s.ShowOriginal(); }
            catch (Exception e) { Plugin.Log.LogError(e); _open = null; }
        }

        internal static void Close()
        {
            if (_open == null) return;
            Screen s = _open;
            _open = null;
            s._sync.Cancel();
            s._mods.Dirs.CollectionChanged -= s.OnModsChanged;
        }

        Screen(ModMenuView view)
        {
            _view = view;
            _original = view.Content;
            _oldH = view.HorizontalAlignment;
            _oldV = view.VerticalAlignment;
            ModMenuViewModel vm = FindViewModel(view);
            if (vm == null) throw new InvalidOperationException("the game's mod list was not found on its menu");
            string xaml;
            using (StreamReader r = new StreamReader(typeof(Screen).Assembly.GetManifestResourceStream("WiModManager.xaml"))) xaml = r.ReadToEnd();
            _root = (FrameworkElement)GUI.ParseXaml(xaml);
            _mods = new Mods(vm);
            _sync = new Sync(_mods);
            _selected = _mods.Active.FirstOrDefault() ?? _mods.All.FirstOrDefault();
            _mods.Dirs.CollectionChanged += OnModsChanged;

            On("TabMods", delegate { _page = 0; });
            On("TabLibrary", delegate { _page = 1; });
            On("TabFriends", delegate { _page = 2; _nextFriends = 0; });
            On("WithNeeds", delegate { Plugin.WithNeeds.Value = !Plugin.WithNeeds.Value; });
            On("BtnBack", delegate { Go(MainMenuView.Instance); });
            On("BtnTools", delegate { Go(new ModdingToolsView()); });
            // The game opens this window inside its own menu, so that has to be showing.
            On("BtnCreate", delegate { ModMenuViewModel menu = _mods.Vm; ShowOriginal(); menu.CreateModCommand.Execute(null); });
            On("BtnClassic", ShowOriginal);
            On("BtnSaveProfile", SaveProfile);
            On("BtnReturn", ReturnToMine);
            On("BtnPasteCode", PasteCode);
            On("BtnCheckCode", CheckCode);
            On("BtnUndo", delegate { _restoring = false; _mods.Undo(); });
            On("BtnApply", Apply);
            Get<TextBox>("Search").TextChanged += delegate { _dirty = true; };
            Get<TextBox>("CodeField").TextChanged += delegate { if (Get<TextBox>("CodeField").Text != _checkedCode) _pasteError = null; _dirty = true; };
            Get<TextBox>("ProfileName").TextChanged += delegate { _dirty = true; };
        }

        static ModMenuViewModel FindViewModel(ModMenuView view)
        {
            ModMenuViewModel vm = view.DataContext as ModMenuViewModel;
            FrameworkElement content = view.Content as FrameworkElement;
            return vm ?? (content == null ? null : content.DataContext as ModMenuViewModel);
        }

        static void Go(object window)
        {
            Close();
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow = window;
        }

        void OnModsChanged(object sender, NotifyCollectionChangedEventArgs e) { _dirty = true; }

        internal static void Tick()
        {
            Screen s = _open;
            if (s == null) return;
            if (Mods.FactsChanged) { Mods.FactsChanged = false; s._dirty = true; }
            if (Needs.Changed) { Needs.Changed = false; s._dirty = true; }
            int known = Needs.Known(s._mods);
            if (known != s._needsKnown) { s._needsKnown = known; s._dirty = true;
#if TEST
                foreach (SearchDirectory d in s._mods.All) foreach (Need n in Needs.Of(s._mods, d)) if (n.Here == null) Plugin.Log.LogInfo("TEST missing: " + Mods.NameOf(d) + " needs " + n.Id);
#endif
            }
            if (s._sync.Dirty) { s._sync.Dirty = false; s._dirty = true; }
            if (s._page == 2 && UnityEngine.Time.realtimeSinceStartup > s._nextFriends)
            {
                s._nextFriends = UnityEngine.Time.realtimeSinceStartup + 3f;
                s._friends = Presence.FriendsInGame();
                s._dirty = true;
            }
            if (s._drag == null && !s._root.IsMouseCaptureWithin) Needs.TakeArrived(s._mods);
            // A held mouse button means a click is in progress; rebuilding now would lose it.
            if (s._dirty && s._drag == null && !s._root.IsMouseCaptureWithin) s.Refresh();
        }

        // ---- small helpers

        T Get<T>(string name) where T : class
        {
            T e = _root.FindName(name) as T;
            if (e == null) throw new InvalidOperationException("layout part missing: " + name);
            return e;
        }

        void On(string name, Action act) { Get<Button>(name).Click += delegate { Do(act); }; }

        void Do(Action act)
        {
            try { act(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
            _dirty = true; // rebuilt next frame, never while a row's own click is still running
        }

        Brush Paint(string key) { return (Brush)_root.FindResource(key); }
        Style Look(string key) { return (Style)_root.FindResource(key); }
        static Visibility Show(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }

        TextBlock Text(string text, string color, float size)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.Foreground = Paint(color);
            t.FontSize = size;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        TextBlock Para(string text, string color, float size, float top)
        {
            TextBlock t = Text(text, color, size);
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(0, top, 0, 0);
            return t;
        }

        Button Btn(string text, string style, Action act)
        {
            Button b = new Button();
            b.Style = Look(style);
            b.Content = text;
            b.Click += delegate { Do(act); };
            return b;
        }

        StackPanel Row(params Button[] buttons)
        {
            StackPanel p = new StackPanel();
            p.Orientation = Orientation.Horizontal;
            p.Margin = new Thickness(0, 12, 0, 0);
            foreach (Button b in buttons) { b.Margin = new Thickness(0, 0, 8, 0); p.Children.Add(b); }
            return p;
        }

        Border Box(string color, float top, params UIElement[] parts)
        {
            Border b = new Border();
            b.Background = color == null ? new SolidColorBrush(Color.FromRgb(0x5A, 0x3A, 0x22)) : Paint(color);
            b.Padding = new Thickness(14, 10, 14, 12);
            b.Margin = new Thickness(0, top, 0, 0);
            StackPanel s = new StackPanel();
            foreach (UIElement p in parts) s.Children.Add(p);
            b.Child = s;
            return b;
        }

        static Grid Columns(params GridLength[] widths)
        {
            Grid g = new Grid();
            foreach (GridLength w in widths) { ColumnDefinition c = new ColumnDefinition(); c.Width = w; g.ColumnDefinitions.Add(c); }
            return g;
        }

        static void Put(Grid g, FrameworkElement e, int column) { Grid.SetColumn(e, column); g.Children.Add(e); }
        static GridLength Px(float v) { return new GridLength(v, GridUnitType.Pixel); }
        static readonly GridLength Star = new GridLength(1, GridUnitType.Star);

        // ---- drawing

        void Refresh()
        {
            _dirty = false;
            _mods.ScanInBackground(); // the game can add a mod while this is open
            Get<FrameworkElement>("PageActive").Visibility = Show(_page == 0);
            Get<FrameworkElement>("PageLibrary").Visibility = Show(_page == 1);
            Get<FrameworkElement>("LibraryTools").Visibility = Show(_page == 1);
            Get<FrameworkElement>("PageFriends").Visibility = Show(_page == 2);
            Get<FrameworkElement>("JoinPanel").Visibility = Show(_page == 2);
            Get<FrameworkElement>("ProfilePanel").Visibility = Show(_page != 2);
            Get<FrameworkElement>("DetailPanel").Visibility = Show(_page != 2);
            string[] tabs = { "TabMods", "TabLibrary", "TabFriends" };
            for (int i = 0; i < tabs.Length; i++) Get<Button>(tabs[i]).Style = Look(i == _page ? "Main" : "Quiet");
            Get<Button>("TabMods").Content = "In use (" + _mods.Active.Count + ")";
            Get<Button>("TabFriends").Content = Presence.Sharing ? "Friends (sharing)" : "Play with friends";
            if (_page == 2) { DrawShare(); DrawJoin(); }
            else { if (_page == 0) DrawActive(); else DrawLibrary(); DrawDetails(); }
            DrawProfiles();
            DrawFooter();
        }

        /// <summary>Names the mods that run code, or null when none of these do.</summary>
        static string CodeNote(IEnumerable<SearchDirectory> mods)
        {
            List<SearchDirectory> list = mods.Where(d => !Self.Is(d)).ToList();
            if (list.Any(d => !Mods.FactsOf(d).Scanned)) return "Checking which of these mods run code.";
            string[] names = list.Where(d => Mods.FactsOf(d).RunsCode).Select(d => Mods.NameOf(d)).ToArray();
            return names.Length == 0 ? null : "Runs code on your PC: " + string.Join(", ", names) + ".";
        }

        string Issue(SearchDirectory d)
        {
            if (d.IsChecked && d.DllFrameworkMissing) return "No mod loader";
            if (d.HasDependencyIssues) return "Needs fixing";
            return Mods.WrongVersion(d) ? "Other version" : null;
        }

        static string IssueText(SearchDirectory d, List<Need> needs)
        {
            // The first line is the tooltip of the original menu ("Click for fixes"); only the reasons are wanted.
            string[] lines = (d.DependencyIssuesText ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string[] rest = lines.Where(l => l.IndexOf("Click for fixes", StringComparison.OrdinalIgnoreCase) < 0).ToArray();
            // The game only knows the number of a mod that is not installed.
            for (int i = 0; i < rest.Length; i++)
            {
                Need n = needs.FirstOrDefault(x => x.Here == null && rest[i].Contains(x.Id.ToString()));
                if (n != null && Needs.KnownName(n) != null) rest[i] = (Needs.IsGone(n) ? "No longer available: " : "Not installed: ") + Needs.KnownName(n);
            }
            return rest.Length > 0 ? string.Join("\n", rest) : "Something this mod needs is missing or in the wrong place.";
        }

        void DrawActive()
        {
            List<SearchDirectory> act = _mods.Active;
            StackPanel list = Get<StackPanel>("ActiveList");
            list.Children.Clear();
            _activeRows.Clear();
            for (int i = 0; i < act.Count; i++)
            {
                SearchDirectory d = act[i];
                Grid g = Columns(Px(22), Px(26), Star, GridLength.Auto, Px(30));
                Border handle = new Border();
                handle.Background = Paint("Clear");
                handle.Cursor = Cursors.SizeNS;
                handle.Child = (UIElement)GUI.ParseXaml("<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" Fill=\"#FF9A9EA1\" Data=\"M0,0H3V3H0Z M5,0H8V3H5Z M0,5H3V8H0Z M5,5H8V8H5Z M0,10H3V13H0Z M5,10H8V13H5Z\"/>");
                TextBlock num = Text((i + 1).ToString(), "Soft", 14);
                num.HorizontalAlignment = HorizontalAlignment.Right;
                HookDrag(handle, d, list);
                Put(g, handle, 0);
                Put(g, num, 1);
                Put(g, NameButton(d), 2);
                string issue = Issue(d);
                if (issue != null) Put(g, Text(issue, "Orange", 14), 3);
                Button off = Btn("\u00D7", "Flat", delegate { _selected = d; _mods.Toggle(d); });
                off.FontSize = 20;
                off.ToolTip = "Turn off";
                Put(g, off, 4);
                Border row = RowBox(d, g);
                _activeRows.Add(row);
                list.Children.Add(row);
            }
            if (act.Count == 0) list.Children.Add(Para("No mods in use, so this is the unmodified game. Turn mods on from the library.", "Soft", 16, 4));
        }

        Border RowBox(SearchDirectory d, Grid g)
        {
            Border row = new Border();
            row.Height = RowHeight;
            row.Background = Paint(d == _selected ? "Selected" : "Clear");
            row.Child = g;
            return row;
        }

        Button NameButton(SearchDirectory d)
        {
            Button b = Btn("", "Flat", delegate { _selected = d; });
            TextBlock t = Text(Mods.NameOf(d), "Ink", 16);
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            b.Content = t;
            return b;
        }

        void HookDrag(Border handle, SearchDirectory d, StackPanel list)
        {
            handle.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (!handle.CaptureMouse()) return;
                _drag = d; _dragTo = -1; e.Handled = true;
            };
            handle.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (_drag != d) return;
                int to = Math.Max(0, Math.Min((int)(e.GetPosition(list).Y / RowHeight), _activeRows.Count - 1));
                if (to == _dragTo) return;
                _dragTo = to;
                int from = _mods.Active.IndexOf(d);
                for (int i = 0; i < _activeRows.Count; i++)
                {
                    bool mark = i == to && to != from;
                    _activeRows[i].BorderBrush = Paint("Red");
                    _activeRows[i].BorderThickness = mark ? (to < from ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2)) : new Thickness(0);
                }
            };
            handle.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (_drag != d) return;
                int to = _dragTo;
                _drag = null; _dragTo = -1;
                handle.ReleaseMouseCapture();
                Do(delegate { _selected = d; if (to >= 0) _mods.MoveTo(d, to); });
            };
            handle.LostMouseCapture += delegate { if (_drag == d) { _drag = null; _dragTo = -1; _dirty = true; } };
        }

        bool Passes(SearchDirectory d, string filter)
        {
            if (filter == "Not in use") return !d.IsChecked;
            if (filter == "Needs attention") return Issue(d) != null;
            if (filter == "Runs code") return Mods.FactsOf(d).RunsCode || Self.Is(d);
            return true;
        }

        void DrawLibrary()
        {
            List<SearchDirectory> all = _mods.All.ToList();
            string query = Get<TextBox>("Search").Text ?? "";
            TextBlock hint = Get<TextBlock>("SearchHint");
            hint.Text = "Search " + Mods.Count(all.Count);
            hint.Visibility = Show(query.Length == 0);

            StackPanel filters = Get<StackPanel>("Filters");
            filters.Children.Clear();
            foreach (string name in new[] { "All", "Not in use", "Needs attention", "Runs code" })
            {
                string f = name;
                Button b = Btn(f == "Needs attention" ? f + " (" + all.Count(d => Issue(d) != null) + ")" : f, "Quiet", delegate { _filter = f; });
                b.Padding = new Thickness(12, 0, 12, 0);
                b.Margin = new Thickness(0, 0, 6, 0);
                b.FontSize = 15;
                if (_filter == f) { b.Background = Paint("Ink"); b.Foreground = Paint("Deep"); }
                filters.Children.Add(b);
            }

            Button with = Get<Button>("WithNeeds");
            StackPanel line = new StackPanel();
            line.Orientation = Orientation.Horizontal;
            line.Children.Add(Tick(Plugin.WithNeeds.Value));
            TextBlock words = Text("Auto turn on mod dependencies", "Ink", 15);
            words.Margin = new Thickness(10, 0, 0, 0);
            line.Children.Add(words);
            with.Content = line;

            StackPanel list = Get<StackPanel>("LibraryList");
            list.Children.Clear();
            string wanted = query.Trim();
            List<SearchDirectory> shown = all.Where(d => Passes(d, _filter) &&
                Mods.NameOf(d).IndexOf(wanted, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            foreach (string group in Mods.Groups)
            {
                List<SearchDirectory> items = shown.Where(d => Mods.GroupOf(d) == group)
                    .OrderBy(d => Mods.NameOf(d), StringComparer.CurrentCultureIgnoreCase).ToList();
                if (items.Count == 0) continue;
                Grid head = Columns(Star, GridLength.Auto);
                head.Margin = new Thickness(8, 10, 10, 4);
                TextBlock title = Text(group, "Yellow", 16);
                title.FontWeight = FontWeight.Bold;
                Put(head, title, 0);
                Put(head, Text(items.Count(d => d.IsChecked) + " of " + items.Count + " in use", "Soft", 14), 1);
                list.Children.Add(head);
                foreach (SearchDirectory item in items)
                {
                    SearchDirectory d = item;
                    Grid g = Columns(Px(38), Star, GridLength.Auto, GridLength.Auto);
                    Button tick = Btn("", "Flat", delegate { _selected = d; _mods.Switch(d); });
                    tick.Padding = new Thickness(9, 0, 0, 0);
                    tick.ToolTip = d.IsChecked ? "Turn off" : "Turn on";
                    tick.Content = Tick(d.IsChecked);
                    Put(g, tick, 0);
                    Put(g, NameButton(d), 1);
                    if (Mods.FactsOf(d).RunsCode && !Mods.IsTool(d)) Put(g, Text("Runs code", "Soft", 14), 2);
                    TextBlock size = Text(Mods.SizeText(Mods.FactsOf(d).Size), "Soft", 14);
                    size.Margin = new Thickness(8, 0, 10, 0);
                    size.MinWidth = 56;
                    size.TextAlignment = TextAlignment.Right;
                    Put(g, size, 3);
                    list.Children.Add(RowBox(d, g));
                }
            }
            if (shown.Count == 0) list.Children.Add(Para("No mods match. Clear the search or choose All.", "Soft", 16, 4));
        }

        UIElement Tick(bool on)
        {
            Border b = new Border();
            b.Width = 20; b.Height = 20;
            b.Background = Paint(on ? "Red" : "Raised");
            if (on)
                b.Child = (UIElement)GUI.ParseXaml("<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Data=\"M3,9 L7,13 14,4\" Stroke=\"#FF14242C\" StrokeThickness=\"2.5\"/>");
            return b;
        }

        void DrawDetails()
        {
            StackPanel p = Get<StackPanel>("Details");
            p.Children.Clear();
            SearchDirectory d = _selected;
            if (d == null || !_mods.Dirs.Contains(d)) return;
            Facts f = Mods.FactsOf(d);
            List<SearchDirectory> act = _mods.Active;
            int at = act.IndexOf(d);

            TextBlock title = Para(Mods.NameOf(d), "Ink", 25, 0);
            title.FontWeight = FontWeight.Bold;
            p.Children.Add(title);
            Fact(p, "Status", at >= 0 ? "In use, " + (at + 1) + " of " + act.Count : "Not in use", 14);
            Fact(p, "Size", f.Size == 0 ? "Unknown" : Mods.SizeText(f.Size), 4);
            Fact(p, "Made for", Mods.MadeFor(d), 4);
            Fact(p, "Type", !f.Scanned ? "Checking" : Mods.IsTool(d) ? "Tool, runs code" : f.RunsCode ? "Content, runs code" : "Content only", 4);
            Fact(p, "Source", d.IsSteam ? "Workshop" : "On this PC", 4);
            List<Need> needs = Needs.Of(_mods, d);
            Needs.LookUpNames(needs);
            for (int i = 0; i < needs.Count; i++) NeedRow(p, i == 0 ? "Needs" : "", d, needs[i]);

            if (Self.IsRunning(d) && !d.IsChecked)
                p.Children.Add(Box(null, 16, Para("After Accept you get the game's own Mod Manager. To come back, tick WiMod Manager there and press Accept." + (Self.FromModFolder ? " Then close the game and start it again." : ""), "Ink", 16, 0)));
            if (Mods.WrongVersion(d))
                p.Children.Add(Box(null, 16, Para("This mod says it is for another game version. You are on " + UnityEngine.Application.version + ", so it may not work.", "Ink", 16, 0)));
            if (d.IsChecked && d.DllFrameworkMissing)
                p.Children.Add(Box(null, 16, Para("This mod runs code, and the game did not find a mod loader for it.", "Ink", 16, 0)));
            if (d.HasDependencyIssues)
            {
                Border box = Box(null, 16, Para(IssueText(d, needs), "Ink", 16, 0));
                if (needs.Count == 0 || needs.Any(Needs.Fixable))
                    ((StackPanel)box.Child).Children.Add(Row(Btn("Fix this", "Main", delegate { _mods.Vm.EnableDependenciesCommand.Execute(d); _mods.Vm.FixDependencyOrderCommand.Execute(d); })));
                p.Children.Add(box);
            }

            Button toggle = Btn(d.IsChecked ? "Turn off" : "Turn on", d.IsChecked ? "Quiet" : "Main", delegate { _mods.Switch(d); });
            toggle.Margin = new Thickness(0, 16, 0, 0);
            p.Children.Add(toggle);
            if (at >= 0)
            {
                Button up = Btn("Up", "Quiet", delegate { _mods.MoveTo(d, at - 1); }), down = Btn("Down", "Quiet", delegate { _mods.MoveTo(d, at + 1); });
                Button top = Btn("To top", "Quiet", delegate { _mods.MoveTo(d, 0); }), bottom = Btn("To bottom", "Quiet", delegate { _mods.MoveTo(d, act.Count - 1); });
                up.IsEnabled = top.IsEnabled = at > 0;
                down.IsEnabled = bottom.IsEnabled = at < act.Count - 1;
                p.Children.Add(Row(up, down, top, bottom));
            }
            Button folder = Btn("Open folder", "Quiet", delegate { _mods.Vm.OpenFolderCommand.Execute(d); });
            if (d.IsSteam) p.Children.Add(Row(Btn("Workshop page", "Quiet", delegate { d.OpenSteamPageCommand.Execute(null); }), folder));
            else p.Children.Add(Row(folder));

            string about = (d.Description ?? "").Trim();
            if (about.Length > 0 && about != "MISSING TEXT") p.Children.Add(Para(about, "Soft", 16, 18));
        }

        void NeedRow(StackPanel p, string label, SearchDirectory d, Need n)
        {
            Grid g = Columns(Px(100), Star, GridLength.Auto);
            g.Margin = new Thickness(0, 4, 0, 0);
            Put(g, Text(label, "Soft", 16), 0);
            bool missing = n.Here == null && !n.Replaced && !Needs.IsGone(n);
            TextBlock name = Para(Needs.NameOf(n), missing ? "Blue" : "Ink", 16, 0);
            name.Margin = new Thickness(0, 0, 10, 0);
            Put(g, name, 1);
            if (missing)
            {
                name.Background = Paint("Clear"); // so the whole name takes the click
                name.ToolTip = "Open its Workshop page";
                name.Cursor = Cursors.Hand;
                name.MouseLeftButtonUp += delegate { Do(delegate { Needs.OpenPage(n.Id); }); };
                Offer offer = Needs.OfferOf(n);
                Fetching now = Needs.DownloadOf(n);
                if (now != null && !now.Failed) Put(g, Text("Downloading " + now.Percent + "%", "Soft", 16), 2);
                else if (offer != null && offer.Usable)
                {
                    Button get = Btn(now != null ? "Try again" : offer.Size > 0 ? "Get it (" + Mods.SizeText(offer.Size) + ")" : "Get it", "Quiet", delegate { Needs.Download(n, d); });
                    get.ToolTip = now != null ? "The download failed or stopped" : "Subscribes to it on the Steam Workshop and downloads it";
                    Put(g, get, 2);
                }
                else Put(g, Btn("Open page", "Quiet", delegate { Needs.OpenPage(n.Id); }), 2);
            }
            else if (n.Here != null && !n.Here.IsChecked && !n.Replaced)
                Put(g, Btn("Turn on", "Quiet", delegate { _mods.TurnOnFor(n.Here, d); }), 2);
            else
                Put(g, Text(n.Replaced ? "Keel does this" : n.Here == null ? "No longer available" : n.TooLow ? "Move it higher" : "On",
                    n.TooLow ? "Orange" : "Soft", 16), 2);
            p.Children.Add(g);
        }

        void Fact(StackPanel p, string label, string value, float top)
        {
            Grid g = Columns(Px(100), Star);
            g.Margin = new Thickness(0, top, 0, 0);
            Put(g, Text(label, "Soft", 16), 0);
            Put(g, Text(value, "Ink", 16), 1);
            p.Children.Add(g);
        }

        // ---- profiles

        void DrawProfiles()
        {
            FileManager files = Singleton<FileManager>.Instance;
            List<string> names = files.GetLoadOrderProfileNames();
            Get<FrameworkElement>("ReturnBar").Visibility = Show(names.Contains(Mods.BackupProfile) && !_restoring);
            string typed = Get<TextBox>("ProfileName").Text ?? "";
            Get<FrameworkElement>("ProfileHint").Visibility = Show(typed.Length == 0);
            Get<Button>("BtnSaveProfile").IsEnabled = typed.Trim().Length > 0;
            if (_page == 2) return;

            StackPanel list = Get<StackPanel>("ProfileList");
            list.Children.Clear();
            if (names.Count == 0) list.Children.Add(Para("No profiles yet. Name the current mods below to save one.", "Soft", 16, 0));
            foreach (string item in names)
            {
                string n = item;
                Grid g = Columns(Star, Px(52), Px(5), Px(66), Px(5), Px(70));
                g.Margin = new Thickness(0, 2, 0, 2);
                TextBlock label = Text(n, "Ink", 15);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.ToolTip = n;
                Put(g, label, 0);
                Button share = Btn(_copiedProfile == n ? "Copied" : "Share", "Quiet", delegate
                {
                    SharedList saved = _mods.ReadProfile(n);
                    if (saved == null) return;
                    SetClipboard(ShareCode.Encode(saved));
                    _copiedProfile = n; _copied = false;
                });
                share.ToolTip = "Copy a code for this profile";
                Button load = Btn("Load", "Quiet", delegate { LoadProfile(n); });
                Button del = Btn(_deleteProfile == n ? "Confirm" : "Delete", _deleteProfile == n ? "Main" : "Quiet", delegate
                {
                    if (_deleteProfile != n) { _deleteProfile = n; return; }
                    files.DeleteLoadOrderProfile(n);
                    _deleteProfile = null;
                });
                load.Height = share.Height = del.Height = 24;
                load.Padding = share.Padding = del.Padding = new Thickness(2, 0, 2, 0);
                Put(g, load, 1);
                Put(g, share, 3);
                Put(g, del, 5);
                list.Children.Add(g);
            }
        }

        void LoadProfile(string name)
        {
            _mods.LoadProfile(name);
            _restoring = name == Mods.BackupProfile;
            _deleteProfile = null;
        }

        void SaveProfile()
        {
            TextBox box = Get<TextBox>("ProfileName");
            // Profiles are sections of an ini file, so brackets and line breaks would damage it.
            string n = new string((box.Text ?? "").Where(c => c != '[' && c != ']' && !char.IsControl(c)).ToArray()).Trim();
            if (n.Length == 0) return;
            Singleton<FileManager>.Instance.SaveLoadOrderProfile(n, _mods.Dirs);
            box.Text = "";
        }

        void ReturnToMine()
        {
            LoadProfile(Mods.BackupProfile);
            _sync.Cancel();
            _page = 0;
        }

        // ---- applying

        void DrawFooter()
        {
            bool changed = _mods.Changed, restart = changed && _mods.RestartNeeded, busy = _sync.Step == SyncStep.Downloading;
            TextBlock status = Get<TextBlock>("Status");
            Button apply = Get<Button>("BtnApply");
            List<SearchDirectory> turnedOn = _mods.TurnedOn;
            apply.IsEnabled = changed && !busy && turnedOn.All(d => Mods.FactsOf(d).Scanned);
            Get<Button>("BtnUndo").IsEnabled = changed && !busy;
            apply.Content = restart ? "Accept and Restart" : "Accept";
            status.Foreground = Paint(changed ? "Yellow" : "Soft");
            if (!changed) { status.Text = "No changes to apply"; return; }
            List<SearchDirectory> a = _mods.SavedActive, b = _mods.Active;
            int on = b.Except(a).Count(), off = a.Except(b).Count();
            List<string> bits = new List<string>();
            if (on > 0) bits.Add(on + " turned on");
            if (off > 0) bits.Add(off + " turned off");
            if (!Enumerable.Intersect(a, b).SequenceEqual(Enumerable.Intersect(b, a))) bits.Add("load order changed");
            string what = string.Join(", ", bits.ToArray());
            status.Text = char.ToUpper(what[0]) + what.Substring(1) + ". " + (restart
                ? "The game will close and start again by itself."
                : "The main menu will reload.");
            string code = CodeNote(turnedOn);
            if (code != null) status.Text += "\n" + code + " Only accept if you trust them.";
        }

        void Apply()
        {
            if (!_mods.Changed || _sync.Step == SyncStep.Downloading || _mods.TurnedOn.Any(d => !Mods.FactsOf(d).Scanned)) return;
            bool restart = _mods.RestartNeeded;
            FileManager files = Singleton<FileManager>.Instance;
            files.SaveDirectories(_mods.Dirs);
            if (_restoring) { files.DeleteLoadOrderProfile(Mods.BackupProfile); _restoring = false; }
            Plugin.Log.LogInfo("Saved " + _mods.Active.Count + " mods in use" + (restart ? ", restarting the game." : ", reloading."));
            if (Presence.Sharing) Presence.Stop();
            if (restart) { Close(); Restarter.Restart(); return; }
            // The same steps as the game's own Accept button.
            Go(new BlankMenuView());
            files.RefreshSearchDirectories();
            IniHandler.invalidateCache();
            IniHandler.invalidateModifierRegistry();
            SceneManager.LoadScene(0);
        }

        // ---- friends

        void DrawShare()
        {
            StackPanel p = Get<StackPanel>("ShareBox");
            p.Children.Clear();
            // Only what is really applied is shared, never half-finished edits.
            SharedList mine = _mods.ToShared(_mods.SavedActive);
            string code = ShareCode.Encode(mine);
            if (Presence.Sharing && code != _sharedCode && Presence.Share(code)) _sharedCode = code;

            TextBlock title = Para("Share my mods", "Ink", 24, 0);
            title.FontWeight = FontWeight.Bold;
            p.Children.Add(title);
            p.Children.Add(Para("Your flags for " + Mods.Count(mine.Mods.Count + mine.LocalCount) + ". If a friend sees the same six, you have the same mods in the same order.", "Soft", 16, 4));
            StackPanel flags = new StackPanel();
            flags.Margin = new Thickness(0, 16, 0, 0);
            flags.Children.Add(Flags.Draw(ShareCode.Letters(mine), 64));
            p.Children.Add(flags);
            if (mine.LocalCount > 0)
                p.Children.Add(Box(null, 14, Para(Mods.Count(mine.LocalCount) + " of yours " + (mine.LocalCount == 1 ? "isn't" : "aren't") + " from the Workshop, so friends can't get " + (mine.LocalCount == 1 ? "it" : "them") + " this way.", "Ink", 16, 0)));
            if (_mods.Changed) p.Children.Add(Para("You have changes that aren't applied yet. Friends get the mods you are using now.", "Orange", 16, 12));

            Button share = Presence.Sharing
                ? Btn("Stop sharing", "Quiet", Presence.Stop)
                : Btn("Share with Steam friends", "Main", delegate { if (Presence.Share(code)) _sharedCode = code; else _pasteError = "Steam didn't accept the list. Use Copy code instead."; });
            p.Children.Add(Row(share, Btn(_copied ? "Code copied" : "Copy code", "Quiet", delegate { SetClipboard(code); _copied = true; _copiedProfile = null; })));
            p.Children.Add(Para(Presence.Sharing
                ? "Sharing is on, also after you leave this menu. It stops when you press Stop sharing, apply changes or close the game."
                : "Sharing shows your list to Steam friends who are in the game. People in the same Steam lobby may be able to see it too. A copied code works for anyone, at any time.", "Soft", 15, 10));
            p.Children.Add(Para("To share a saved profile instead, press Share next to it under Mod Profiles.", "Soft", 15, 6));

            TextBlock head = Para("Friends in Sea Power now", "Ink", 19, 26);
            head.FontWeight = FontWeight.Bold;
            p.Children.Add(head);
            if (_friends.Count == 0) p.Children.Add(Para("None of your Steam friends are in the game.", "Soft", 16, 6));
            string myLetters = ShareCode.Letters(mine);
            foreach (Friend item in _friends)
            {
                Friend f = item;
                Grid g = Columns(Star, GridLength.Auto, GridLength.Auto);
                g.Margin = new Thickness(0, 8, 0, 0);
                TextBlock who = Text(f.Name, "Ink", 16);
                who.TextTrimming = TextTrimming.CharacterEllipsis;
                Put(g, who, 0);
                bool same = f.List != null && ShareCode.Letters(f.List) == myLetters;
                TextBlock state = Text(f.List == null ? "Not sharing" : same ? "Same mods as you" : Mods.Count(f.List.Mods.Count + f.List.LocalCount), same ? "Blue" : "Soft", 16);
                state.Margin = new Thickness(12, 0, 12, 0);
                Put(g, state, 1);
                if (f.List != null && !same)
                {
                    Button use = Btn("Compare", "Quiet", delegate { _pasteError = null; _sync.Start(f.List, f.Name); });
                    use.IsEnabled = _sync.Step != SyncStep.Downloading;
                    Put(g, use, 2);
                }
                p.Children.Add(g);
            }
        }

        void DrawJoin()
        {
            StackPanel p = Get<StackPanel>("JoinBox");
            p.Children.Clear();
            string typed = Get<TextBox>("CodeField").Text ?? "";
            bool busy = _sync.Step == SyncStep.Downloading;
            Get<FrameworkElement>("CodeHint").Visibility = Show(typed.Length == 0);
            Get<Button>("BtnCheckCode").IsEnabled = typed.Trim().Length > 0 && !busy;
            Get<Button>("BtnPasteCode").IsEnabled = !busy;
            string error = _pasteError ?? _sync.Error;
            if (error != null) p.Children.Add(Para(error, "Orange", 16, 12));
            if (_sync.Note != null) p.Children.Add(Para(_sync.Note, "Orange", 16, 12));

            if (_sync.Step == SyncStep.Checking) p.Children.Add(Para("Looking up mods on the Workshop", "Soft", 16, 20));
            else if (_sync.Step == SyncStep.Review) DrawReview(p);
            else if (_sync.Step == SyncStep.Downloading) DrawDownload(p);
            else if (_sync.Step == SyncStep.Done) DrawDone(p);
        }

        void PasteCode()
        {
            string copied = GetClipboard() ?? "";
            if (copied.Length > ShareCode.MaxLength)
            {
                _checkedCode = "";
                Get<TextBox>("CodeField").Text = "";
                _sync.Cancel();
                _pasteError = "The text you copied is too long to be a mod code.";
                return;
            }
            _checkedCode = copied.Trim();
            Get<TextBox>("CodeField").Text = _checkedCode;
            CheckCode();
        }

        void CheckCode()
        {
            SharedList list;
            _checkedCode = Get<TextBox>("CodeField").Text;
            _sync.Cancel(); // an earlier result must not stay on screen next to an error
            if (ShareCode.TryDecode(Get<TextBox>("CodeField").Text, out list, out _pasteError)) _sync.Start(list, "your friend");
        }
#if TEST
        // The test build uses a file so testing leaves the player's clipboard alone.
        static readonly string TestFile = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "wimod-test.txt");
        static void SetClipboard(string text) { File.WriteAllText(TestFile, text); }
        static string GetClipboard() { return File.ReadAllText(TestFile); }
#else
        static void SetClipboard(string text) { UnityEngine.GUIUtility.systemCopyBuffer = text; }
        static string GetClipboard() { return UnityEngine.GUIUtility.systemCopyBuffer; }
#endif

        static string NotOnWorkshop(int n) { return Mods.Count(n) + (n == 1 ? " that isn't on the Workshop" : " that aren't on the Workshop"); }

        void Change(StackPanel p, string color, string title, IEnumerable<string> names)
        {
            TextBlock t = Para(title, color, 17, 14);
            t.FontWeight = FontWeight.Bold;
            p.Children.Add(t);
            if (names != null) p.Children.Add(Para(string.Join(", ", names.ToArray()), "Ink", 16, 2));
        }

        void DrawReview(StackPanel p)
        {
            SharedList target = _sync.Target;
            List<SearchDirectory> now = _mods.Active;
            List<SearchDirectory> keep = _mods.LoadersToKeep(target);
            List<SearchDirectory> theirs = target.Mods.Select(m => _mods.Find(m.Id)).Where(d => d != null).ToList();
            List<SearchDirectory> on = theirs.Where(d => !d.IsChecked).ToList();
            List<SearchDirectory> off = now.Where(d => !theirs.Contains(d) && !keep.Contains(d) && !Self.Is(d)).ToList();
            bool reorder = !now.Where(d => theirs.Contains(d)).SequenceEqual(theirs.Where(d => d.IsChecked));
            bool work = _sync.ToGet.Count + _sync.Outdated.Count + on.Count + off.Count > 0 || reorder;

            bool named = target.Name != null;
            TextBlock head = Para(named ? "Profile: " + target.Name : work ? "To match " + _sync.From : "Nothing to change", "Ink", 20, 20);
            head.FontWeight = FontWeight.Bold;
            p.Children.Add(head);
            StackPanel flags = new StackPanel();
            flags.Margin = new Thickness(0, 10, 0, 0);
            flags.Children.Add(Flags.Draw(ShareCode.Letters(target), 34));
            p.Children.Add(flags);
            if (named) p.Children.Add(Para(Mods.Count(target.Mods.Count + target.LocalCount) + ". " + (work ? "Compared with the mods you use now:" : "You are using these same mods now."), "Soft", 16, 10));

            if (_sync.ToGet.Count > 0) Change(p, "Yellow", "Download " + Mods.Count(_sync.ToGet.Count) + (_sync.DownloadSize > 0 ? ", " + Mods.SizeText(_sync.DownloadSize) : ""), _sync.ToGet.Select(m => m.Name));
            if (_sync.Outdated.Count > 0) Change(p, "Yellow", "Update " + Mods.Count(_sync.Outdated.Count), _sync.Outdated.Select(d => Mods.NameOf(d)));
            if (on.Count > 0) Change(p, "Blue", "Turn on " + Mods.Count(on.Count) + " you already have", on.Select(d => Mods.NameOf(d)));
            if (off.Count > 0) Change(p, "Orange", "Turn off " + Mods.Count(off.Count), off.Select(d => Mods.NameOf(d)));
            if (reorder) Change(p, "Blue", "Change the load order", null);
            if (keep.Count > 0) p.Children.Add(Para(string.Join(", ", keep.Select(d => Mods.NameOf(d)).ToArray()) + " stays on, because it loads your code mods. Seapower Multiplayer may still mention a difference.", "Soft", 16, 14));
            if (_sync.NewerHere.Count > 0) p.Children.Add(Box(null, 14, Para("You have a newer version of " + string.Join(", ", _sync.NewerHere.Select(d => Mods.NameOf(d)).ToArray()) + ". Your friend needs to update.", "Ink", 16, 0)));
            if (_sync.Unavailable.Count + target.LocalCount > 0)
                p.Children.Add(Box(null, 14, Para("Can't be matched: " + string.Join(", ", _sync.Unavailable.Concat(target.LocalCount > 0 ? new[] { NotOnWorkshop(target.LocalCount) } : new string[0]).ToArray()) + ".", "Ink", 16, 0)));
            string code = CodeNote(on);
            bool fetch = _sync.ToGet.Count + _sync.Outdated.Count > 0;
            if (fetch || code != null)
                p.Children.Add(Box(null, 14, Para((code != null ? code + " " : "") +
                    (fetch ? "Mods you download or update may also run code. You will see which ones before they are turned on. " : "") + "Only continue if you trust these mods.", "Ink", 16, 0)));
            if (_sync.ToGet.Count > 0) p.Children.Add(Para("Downloading subscribes you to these mods in Steam.", "Soft", 15, 10));
            Button save = Btn(named && fetch ? "Download and save" : "Save as profile", named ? "Main" : "Quiet", delegate { _sync.Accept(true); });
            Button use = Btn(named ? "Use it now" : fetch ? "Download and match" : "Match mods", named ? "Quiet" : "Main", delegate { _sync.Accept(false); });
            Button cancel = Btn("Cancel", "Quiet", _sync.Cancel);
            p.Children.Add(!work ? Row(save, cancel) : named ? Row(save, use, cancel) : Row(use, save, cancel));
            p.Children.Add(Para("Saving it as a profile leaves the mods you use now as they are.", "Soft", 15, 10));
        }

        void DrawDownload(StackPanel p)
        {
            double part = _sync.BytesTotal == 0 ? 0 : Math.Min(1.0, (double)_sync.BytesDone / _sync.BytesTotal);
            p.Children.Add(Para("Downloading from the Workshop, " + (int)(part * 100) + "%", "Ink", 18, 20));
            Grid bar = Columns(new GridLength((float)Math.Max(part, 0.001), GridUnitType.Star), new GridLength((float)Math.Max(1 - part, 0.001), GridUnitType.Star));
            bar.Height = 12;
            bar.Background = Paint("Deep");
            bar.Margin = new Thickness(0, 10, 0, 0);
            Border fill = new Border();
            fill.Background = Paint("Red");
            Put(bar, fill, 0);
            p.Children.Add(bar);
            p.Children.Add(Para("Stay on this menu until it finishes. Large mods can take a while.", "Soft", 15, 10));
            p.Children.Add(Row(Btn("Stop", "Quiet", _sync.Cancel)));
        }

        void DrawDone(StackPanel p)
        {
            List<string> gaps = _sync.Failed.Concat(_sync.Unavailable).ToList();
            bool all = gaps.Count == 0 && _sync.Target.LocalCount == 0;
            string saved = _sync.SavedAs;
            TextBlock head = Para(saved != null ? "Saved as \"" + saved + "\"" : all ? "Your list now matches" : "Your list matches, except for some mods", "Ink", 20, 0);
            head.FontWeight = FontWeight.Bold;
            List<UIElement> parts = new List<UIElement> { head };
            if (gaps.Count > 0) parts.Add(Para((saved != null ? "Left out: " : "Not matched: ") + string.Join(", ", gaps.ToArray()) + ".", "Ink", 16, 6));
            if (_sync.Target.LocalCount > 0) parts.Add(Para("Your friend's list also has " + NotOnWorkshop(_sync.Target.LocalCount) + ".", "Ink", 16, 6));
            string code = CodeNote(_sync.Target.Mods.Select(m => _mods.Find(m.Id)).Where(d => d != null && (saved != null || !_mods.SavedActive.Contains(d))));
            if (code != null) parts.Add(Para(code + " Only use them if you trust them.", "Orange", 16, 6));
            if (_sync.ToGet.Count > 0) parts.Add(Para("You stay subscribed to the downloaded mods until you unsubscribe in Steam.", "Soft", 15, 6));
            if (saved != null)
            {
                parts.Add(Para("It is in your Mod Profiles. The mods you use now haven't changed.", "Ink", 16, 6));
                parts.Add(Row(Btn("Load it now", "Quiet", delegate { LoadProfile(saved); _sync.Cancel(); _page = 0; })));
            }
            else parts.Add(Para(_mods.Changed ? "Press \"" + Get<Button>("BtnApply").Content + "\" below to start using it. Your own list is saved." : "Nothing left to apply.", "Ink", 16, 6));
            p.Children.Add(Box("Selected", 20, parts.ToArray()));
        }
    }
}
