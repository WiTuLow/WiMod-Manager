using System.Text;

namespace WiModManager
{
    /// <summary>International maritime signal flags, drawn on a 60 by 60 square.</summary>
    static class Flags
    {
        const string Y = "#FFF7C920", B = "#FF1F5FAE", R = "#FFCF3030", W = "#FFFFFFFF", K = "#FF10181C";
        const string Diag1 = "M0,0 L9,0 60,51 60,60 51,60 0,9Z", Diag2 = "M60,0 L60,9 9,60 0,60 0,51 51,0Z";

        static string Box(double x, double y, double w, double h)
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "M{0},{1} L{2},{1} {2},{3} {0},{3}Z", x, y, x + w, y + h);
        }

        // Pairs of colour and shape, painted in order.
        static string[] Shapes(char c)
        {
            string all = Box(0, 0, 60, 60);
            switch (c)
            {
                case 'A': return new[] { W, all, B, "M30,0 L60,0 48,30 60,60 30,60Z" };
                case 'B': return new[] { R, "M0,0 L60,0 48,30 60,60 0,60Z" };
                case 'C': return new[] { B, all, W, Box(0, 12, 60, 36), R, Box(0, 24, 60, 12) };
                case 'D': return new[] { Y, all, B, Box(0, 15, 60, 30) };
                case 'E': return new[] { B, all, R, Box(0, 30, 60, 30) };
                case 'F': return new[] { W, all, R, "M30,0 L60,30 30,60 0,30Z" };
                case 'G': return new[] { Y, all, B, Box(10, 0, 10, 60) + Box(30, 0, 10, 60) + Box(50, 0, 10, 60) };
                case 'H': return new[] { W, all, R, Box(30, 0, 30, 60) };
                case 'I': return new[] { Y, all, K, "M15,30 A15,15 0 1 1 45,30 A15,15 0 1 1 15,30Z" };
                case 'J': return new[] { B, all, W, Box(0, 20, 60, 20) };
                case 'K': return new[] { Y, all, B, Box(30, 0, 30, 60) };
                case 'L': return new[] { Y, all, K, Box(30, 0, 30, 30) + Box(0, 30, 30, 30) };
                case 'M': return new[] { B, all, W, Diag1, W, Diag2 };
                case 'N':
                    StringBuilder sb = new StringBuilder();
                    for (int r = 0; r < 4; r++) for (int q = 0; q < 4; q++) if ((r + q) % 2 == 1) sb.Append(Box(q * 15, r * 15, 15, 15));
                    return new[] { B, all, W, sb.ToString() };
                case 'O': return new[] { Y, all, R, "M0,0 L60,0 60,60Z" };
                case 'P': return new[] { B, all, W, Box(20, 20, 20, 20) };
                case 'Q': return new[] { Y, all };
                case 'R': return new[] { R, all, Y, Box(24, 0, 12, 60), Y, Box(0, 24, 60, 12) };
                case 'S': return new[] { W, all, B, Box(20, 20, 20, 20) };
                case 'T': return new[] { R, all, W, Box(20, 0, 20, 60), B, Box(40, 0, 20, 60) };
                case 'U': return new[] { R, all, W, Box(30, 0, 30, 30) + Box(0, 30, 30, 30) };
                case 'V': return new[] { W, all, R, Diag1, R, Diag2 };
                case 'W': return new[] { B, all, W, Box(10, 10, 40, 40), R, Box(20, 20, 20, 20) };
                case 'X': return new[] { W, all, B, Box(24, 0, 12, 60), B, Box(0, 24, 60, 12) };
                case 'Y': return new[] { Y, all, R, "M12,0 L24,0 0,24 0,12Z M36,0 L48,0 0,48 0,36Z M60,0 L60,12 12,60 0,60Z M60,24 L60,36 36,60 24,60Z M60,48 L60,60 48,60Z" };
                default: return new[] { Y, "M0,0 L60,0 30,30Z", B, "M60,0 L60,60 30,30Z", R, "M60,60 L0,60 30,30Z", K, "M0,60 L0,0 30,30Z" };
            }
        }

        internal static Noesis.UIElement Draw(string letters, int size)
        {
            StringBuilder x = new StringBuilder("<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Orientation=\"Horizontal\" HorizontalAlignment=\"Left\">");
            foreach (char c in letters)
            {
                x.Append("<StackPanel Margin=\"0,0,8,0\"><Viewbox Width=\"").Append(size).Append("\" Height=\"").Append(size).Append("\"><Canvas Width=\"60\" Height=\"60\">");
                string[] s = Shapes(c);
                for (int i = 0; i < s.Length; i += 2) x.Append("<Path Fill=\"").Append(s[i]).Append("\" Data=\"").Append(s[i + 1]).Append("\"/>");
                x.Append("</Canvas></Viewbox>");
                if (size >= 40) x.Append("<TextBlock HorizontalAlignment=\"Center\" FontSize=\"20\" FontWeight=\"Bold\" Margin=\"0,4,0,0\" Text=\"").Append(c).Append("\"/>");
                x.Append("</StackPanel>");
            }
            x.Append("</StackPanel>");
            return (Noesis.UIElement)Noesis.GUI.ParseXaml(x.ToString());
        }
    }
}
