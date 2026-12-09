using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;

namespace HappKillSwitch
{
    [DataContract]
    public class TargetApp
    {
        [DataMember]
        public string Name { get; set; }

        [DataMember]
        public string ExePath { get; set; }

        [DataMember]
        public bool Enabled { get; set; }

        public TargetApp()
        {
            Name = string.Empty;
            ExePath = string.Empty;
            Enabled = true;
        }
    }

    [DataContract]
    public class AppSettings
    {
        public const int VpnModeHappAuto = 0;
        public const int VpnModeCustomProcess = 1;
        public const int VpnModeNetworkAdapter = 2;

        public const int ActionKillProcess = 0;
        public const int ActionFirewallBlock = 1;
        public const int ActionKillAndFirewall = 2;

        [DataMember]
        public int VpnMode { get; set; }

        [DataMember]
        public string CustomVpnExePath { get; set; }

        [DataMember]
        public string CustomAdapterName { get; set; }

        [DataMember]
        public int ActionMode { get; set; }

        [DataMember]
        public bool AutoRelaunch { get; set; }

        [DataMember]
        public bool DeepConnectivityCheck { get; set; }

        [DataMember]
        public bool MinimizeToTrayOnClose { get; set; }

        [DataMember]
        public bool MonitoringEnabled { get; set; }

        [DataMember]
        public List<TargetApp> TargetApps { get; set; }

        public AppSettings()
        {
            VpnMode = VpnModeHappAuto;
            CustomVpnExePath = string.Empty;
            CustomAdapterName = string.Empty;
            ActionMode = ActionKillProcess;
            AutoRelaunch = true;
            DeepConnectivityCheck = true;
            MinimizeToTrayOnClose = true;
            MonitoringEnabled = true;
            TargetApps = new List<TargetApp>();
        }
    }

    internal static class AppConfig
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "HappKillSwitch";

        public static string GetSettingsPath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string localPath = Path.Combine(exeDir, "settings.json");
            if (File.Exists(localPath))
            {
                return localPath;
            }

            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HappKillSwitch");
            Directory.CreateDirectory(appDataDir);
            return Path.Combine(appDataDir, "settings.json");
        }

        public static AppSettings Load()
        {
            return LoadFrom(GetSettingsPath());
        }

        public static AppSettings LoadFrom(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return new AppSettings();
                }

                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0)
                {
                    return new AppSettings();
                }

                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppSettings));
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    AppSettings loaded = serializer.ReadObject(ms) as AppSettings;
                    if (loaded != null)
                    {
                        if (loaded.TargetApps == null)
                        {
                            loaded.TargetApps = new List<TargetApp>();
                        }
                        if (loaded.CustomVpnExePath == null)
                        {
                            loaded.CustomVpnExePath = string.Empty;
                        }
                        if (loaded.CustomAdapterName == null)
                        {
                            loaded.CustomAdapterName = string.Empty;
                        }
                        return loaded;
                    }
                }
            }
            catch
            {
            }

            return new AppSettings();
        }

        public static void Save(AppSettings settings)
        {
            SaveTo(settings, GetSettingsPath());
        }

        public static void SaveTo(AppSettings settings, string path)
        {
            if (settings == null)
            {
                return;
            }

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppSettings));
            string json;
            using (MemoryStream ms = new MemoryStream())
            {
                serializer.WriteObject(ms, settings);
                json = Encoding.UTF8.GetString(ms.ToArray());
            }

            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Copy(tempPath, path, true);
            File.Delete(tempPath);
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetAutoStart(bool enabled, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                {
                    if (key == null)
                    {
                        return;
                    }
                    if (enabled)
                    {
                        key.SetValue(RunValueName, "\"" + exePath + "\" --minimized");
                    }
                    else
                    {
                        if (key.GetValue(RunValueName) != null)
                        {
                            key.DeleteValue(RunValueName, false);
                        }
                    }
                }
            }
            catch
            {
            }
        }
    }
}
