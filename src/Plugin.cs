using System;
using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using SeapowerUI;
using UnityEngine;

namespace WiModManager
{
    [BepInPlugin("wimod.manager", "WiMod Manager", "0.3.4")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled, WithNeeds;

        void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Show the new mod menu instead of the game's own.");
            WithNeeds = Config.Bind("General", "TurnOnNeededMods", true, "Turning on a mod also turns on the installed mods it needs.");
            try { Self.AddToModList(); }
            catch (Exception e) { Log.LogWarning("Could not add WiMod Manager to the mod list: " + e.Message); }
            try
            {
                Harmony harmony = new Harmony("wimod.manager");
                harmony.Patch(AccessTools.Constructor(typeof(ModMenuView), Type.EmptyTypes),
                    null, new HarmonyMethod(typeof(Plugin), "AfterModMenuOpened"));
                Log.LogInfo("Ready, started from " + (Self.FromModFolder ? "its mod folder" : "BepInEx\\plugins") + ". The new menu opens from Mod Manager.");
            }
            catch (Exception e)
            {
                Log.LogError("Could not hook the mod menu, so the game's own menu stays: " + e);
            }
        }

        static void AfterModMenuOpened(ModMenuView __instance)
        {
            if (!Enabled.Value) return;
            Noesis.UIElement original = null;
            try
            {
                if (Self.SavedTick() == false) return; // turned off in the mod list
                original = __instance.Content as Noesis.UIElement;
                Screen.Open(__instance);
            }
            catch (Exception e)
            {
                Log.LogError("The new menu failed to open, showing the game's own: " + e);
                try { Screen.Close(); if (original != null) __instance.Content = original; }
                catch (Exception e2) { Log.LogError(e2); }
            }
        }
    }

    /// <summary>Runs per-frame work and coroutines; survives the scene reload that applying mods does.</summary>
    public sealed class Runner : MonoBehaviour
    {
        static Runner _instance;

        internal static Runner Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("WiModManager");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    go.hideFlags = HideFlags.HideAndDontSave;
                    _instance = go.AddComponent<Runner>();
                }
                return _instance;
            }
        }

        internal static Coroutine Run(IEnumerator routine) { return Instance.StartCoroutine(routine); }

        void Update()
        {
            try { Screen.Tick(); }
            catch (Exception e) { Plugin.Log.LogError(e); Screen.GiveUp(); }
        }
    }
}
