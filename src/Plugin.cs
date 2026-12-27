using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace ParalivesOnline
{
    [BepInPlugin("paralives.online", "Paralives Online", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Version = "0.4.0";
        internal static ManualLogSource Log;
        public static bool Testing => DataPathPatch.Override != null && TestDriver.Mode != null;

        private void Awake()
        {
            Log = Logger;
            Application.runInBackground = true;
            new Harmony("paralives.online").PatchAll();
            gameObject.AddComponent<Session>();
            gameObject.AddComponent<Panel>();
            gameObject.AddComponent<Social>();
            if (BetaReport.On) gameObject.AddComponent<BetaReport>();
            if (TestDriver.Mode != null) gameObject.AddComponent<TestDriver>();
            Log.LogInfo($"boot unity={Application.unityVersion} data={Application.persistentDataPath}");
        }
    }

    // Test environment only: gives each instance its own saves and options folder.
    [HarmonyPatch(typeof(Application), nameof(Application.persistentDataPath), MethodType.Getter)]
    internal static class DataPathPatch
    {
        internal static readonly string Override = Environment.GetEnvironmentVariable("PMP_DATA");
        private static bool Prepare() => !string.IsNullOrEmpty(Override);

        private static bool Prefix(ref string __result)
        {
            __result = Override;
            return false;
        }
    }
}
