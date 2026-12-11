using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml;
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

        public const string ScheduledTaskName = "HappKillSwitch";

        public static bool IsLegacyRegistryAutoStartEnabled()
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

        public static void RemoveLegacyRegistryAutoStart()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                {
                    if (key != null && key.GetValue(RunValueName) != null)
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
            }
        }

        public static string BuildElevatedTaskXml(string exePath, string userSid)
        {
            string escapedExe = SecurityElement.Escape(exePath ?? string.Empty);
            string workDir = string.Empty;
            try
            {
                workDir = Path.GetDirectoryName(exePath) ?? string.Empty;
            }
            catch
            {
            }
            string escapedDir = SecurityElement.Escape(workDir);
            string escapedSid = SecurityElement.Escape(userSid ?? string.Empty);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>Starts HappKillSwitch with administrator privileges at user logon</Description>");
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            if (!string.IsNullOrEmpty(escapedSid))
            {
                sb.AppendLine(string.Format("      <UserId>{0}</UserId>", escapedSid));
            }
            sb.AppendLine("      <Delay>PT2S</Delay>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            if (!string.IsNullOrEmpty(escapedSid))
            {
                sb.AppendLine(string.Format("      <UserId>{0}</UserId>", escapedSid));
            }
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>5</Priority>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine(string.Format("      <Command>{0}</Command>", escapedExe));
            sb.AppendLine("      <Arguments>--minimized</Arguments>");
            if (!string.IsNullOrEmpty(escapedDir))
            {
                sb.AppendLine(string.Format("      <WorkingDirectory>{0}</WorkingDirectory>", escapedDir));
            }
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        public static bool IsElevatedTaskRegistered(out string registeredExePath)
        {
            registeredExePath = string.Empty;
            try
            {
                Type schedType = Type.GetTypeFromProgID("Schedule.Service");
                if (schedType == null)
                {
                    return false;
                }
                dynamic svc = Activator.CreateInstance(schedType);
                svc.Connect();
                dynamic folder = svc.GetFolder("\\");
                dynamic task = folder.GetTask(ScheduledTaskName);
                if (task == null)
                {
                    return false;
                }
                bool enabled = (bool)task.Enabled;
                string xml = task.Xml as string;
                if (!string.IsNullOrEmpty(xml))
                {
                    XmlDocument doc = new XmlDocument();
                    doc.LoadXml(xml);
                    XmlNodeList nodes = doc.GetElementsByTagName("Command");
                    if (nodes != null && nodes.Count > 0)
                    {
                        registeredExePath = (nodes[0].InnerText ?? string.Empty).Trim();
                    }
                }
                return enabled;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsAutoStartEnabled()
        {
            string dummy;
            return IsElevatedTaskRegistered(out dummy) || IsLegacyRegistryAutoStartEnabled();
        }

        public static bool RegisterElevatedAutoStartTask(string exePath, out string errorMessage)
        {
            errorMessage = string.Empty;
            try
            {
                Type schedType = Type.GetTypeFromProgID("Schedule.Service");
                if (schedType == null)
                {
                    errorMessage = "Планировщик заданий Windows (Schedule.Service) недоступен.";
                    return false;
                }

                string sid = string.Empty;
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                if (id != null && id.User != null)
                {
                    sid = id.User.Value;
                }

                string xml = BuildElevatedTaskXml(exePath, sid);
                dynamic svc = Activator.CreateInstance(schedType);
                svc.Connect();
                dynamic folder = svc.GetFolder("\\");
                folder.RegisterTask(ScheduledTaskName, xml, 6, null, null, 3, null);
                RemoveLegacyRegistryAutoStart();
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static bool UnregisterElevatedAutoStartTask(out string errorMessage)
        {
            errorMessage = string.Empty;
            RemoveLegacyRegistryAutoStart();
            try
            {
                Type schedType = Type.GetTypeFromProgID("Schedule.Service");
                if (schedType == null)
                {
                    return true;
                }
                dynamic svc = Activator.CreateInstance(schedType);
                svc.Connect();
                dynamic folder = svc.GetFolder("\\");
                try
                {
                    dynamic existing = folder.GetTask(ScheduledTaskName);
                    if (existing != null)
                    {
                        folder.DeleteTask(ScheduledTaskName, 0);
                    }
                }
                catch
                {
                }
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}
