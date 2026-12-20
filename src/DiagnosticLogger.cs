using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.Win32;

namespace HappKillSwitch
{
    internal static class DiagnosticLogger
    {
        public const string AppVersion = "1.2.0";

        private static readonly object FileLock = new object();
        private const int MaxLogFileBytes = 524288;
        private const int KeepTailBytes = 262144;
        private const int MaxExportLogBytes = 122880;
        private const string SnapshotStartMarker = "--- НАЧАЛО ДИАГНОСТИЧЕСКОГО СНИМКА ---";
        private const string SnapshotEndMarker = "--- КОНЕЦ ДИАГНОСТИЧЕСКОГО СНИМКА ---";

        private static readonly string[] KnownVpnProcessNames = new string[]
        {
            "Happ",
            "happd",
            "xray",
            "sing-box",
            "tun2proxy-bin",
            "antifilter",
            "AmneziaVPN",
            "AmneziaWG",
            "awg-go",
            "wireguard",
            "Hiddify",
            "HiddifyCli",
            "v2rayN",
            "nekobox",
            "nekoray",
            "throne",
            "clash",
            "clash-verge",
            "verge-mihomo",
            "mihomo",
            "openvpn",
            "Outline",
            "goodbyedpi",
            "winws"
        };

        public static string GetLogDirectory()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HappKillSwitch");
            try
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }
            catch
            {
            }
            return dir;
        }

        public static string GetLogFilePath()
        {
            return Path.Combine(GetLogDirectory(), "happkillswitch.log");
        }

        public static string MaskSensitivePaths(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string result = text;
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(userProfile))
                {
                    result = ReplaceIgnoreCase(result, userProfile, @"C:\Users\<USER>");
                    string slashProfile = userProfile.Replace('\\', '/');
                    result = ReplaceIgnoreCase(result, slashProfile, "C:/Users/<USER>");
                }

                string userName = Environment.UserName;
                if (!string.IsNullOrEmpty(userName) && userName.Length >= 2)
                {
                    result = ReplaceIgnoreCase(result, @"\Users\" + userName, @"\Users\<USER>");
                    result = ReplaceIgnoreCase(result, "/Users/" + userName, "/Users/<USER>");
                }
            }
            catch
            {
            }

            return result;
        }

        private static string ReplaceIgnoreCase(string source, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(oldValue))
            {
                return source;
            }

            int idx = source.IndexOf(oldValue, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return source;
            }

            StringBuilder sb = new StringBuilder(source.Length);
            int start = 0;
            while (idx >= 0)
            {
                sb.Append(source, start, idx - start);
                sb.Append(newValue);
                start = idx + oldValue.Length;
                idx = source.IndexOf(oldValue, start, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(source, start, source.Length - start);
            return sb.ToString();
        }

        public static void AppendPersistentLog(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }
            AppendRawBlock(MaskSensitivePaths(line) + Environment.NewLine);
        }

        public static void RecordIncidentSnapshot(AppSettings settings, VpnCheckResult check, string incidentTitle)
        {
            try
            {
                string snapshot = BuildDiagnosticSnapshot(settings, check, incidentTitle);
                StringBuilder block = new StringBuilder();
                block.AppendLine(SnapshotStartMarker);
                block.AppendLine(snapshot.TrimEnd());
                block.AppendLine(SnapshotEndMarker);
                AppendRawBlock(MaskSensitivePaths(block.ToString()));
            }
            catch
            {
            }
        }

        private static void AppendRawBlock(string text)
        {
            try
            {
                lock (FileLock)
                {
                    string path = GetLogFilePath();
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > MaxLogFileBytes)
                    {
                        TrimLogFileUnlocked(path);
                    }
                    File.AppendAllText(path, text, new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        private static void TrimLogFileUnlocked(string path)
        {
            try
            {
                byte[] all = File.ReadAllBytes(path);
                if (all.Length <= KeepTailBytes)
                {
                    return;
                }
                int startIdx = all.Length - KeepTailBytes;
                while (startIdx < all.Length && all[startIdx] != (byte)'\n')
                {
                    startIdx++;
                }
                if (startIdx < all.Length)
                {
                    startIdx++;
                }
                int len = all.Length - startIdx;
                if (len <= 0)
                {
                    return;
                }
                byte[] tail = new byte[len];
                Buffer.BlockCopy(all, startIdx, tail, 0, len);
                File.WriteAllBytes(path, tail);
            }
            catch
            {
            }
        }

        public static List<string> ReadRecentLogTail(int maxLines)
        {
            List<string> events = new List<string>();
            if (maxLines <= 0)
            {
                return events;
            }

            try
            {
                string path = GetLogFilePath();
                string[] lines;
                lock (FileLock)
                {
                    if (!File.Exists(path))
                    {
                        return events;
                    }
                    lines = File.ReadAllLines(path, Encoding.UTF8);
                }

                bool insideSnapshot = false;
                List<string> singleLines = new List<string>();
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (ln == SnapshotStartMarker)
                    {
                        insideSnapshot = true;
                        continue;
                    }
                    if (ln == SnapshotEndMarker)
                    {
                        insideSnapshot = false;
                        continue;
                    }
                    if (!insideSnapshot && !string.IsNullOrEmpty(ln.Trim()))
                    {
                        singleLines.Add(ln);
                    }
                }

                int start = Math.Max(0, singleLines.Count - maxLines);
                for (int i = start; i < singleLines.Count; i++)
                {
                    events.Add(singleLines[i]);
                }
            }
            catch
            {
            }

            return events;
        }

        public static void ClearPersistentLog()
        {
            try
            {
                lock (FileLock)
                {
                    string path = GetLogFilePath();
                    if (File.Exists(path))
                    {
                        File.WriteAllText(path, string.Empty, new UTF8Encoding(false));
                    }
                }
            }
            catch
            {
            }
        }

        public static string BuildDiagnosticSnapshot(AppSettings settings, VpnCheckResult lastCheck, string triggerTitle)
        {
            StringBuilder sb = new StringBuilder();
            string regTaskExe;
            bool taskRegistered = AppConfig.IsElevatedTaskRegistered(out regTaskExe);

            sb.AppendLine(string.Format("HappKillSwitch v{0} — Диагностический отчёт", AppVersion));
            sb.AppendLine(string.Format("Время: {0}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            sb.AppendLine(string.Format("Событие: {0}", string.IsNullOrEmpty(triggerTitle) ? "Снимок состояния" : triggerTitle));
            sb.AppendLine(string.Format("ОС: {0} (x64={1})", Environment.OSVersion, Environment.Is64BitOperatingSystem ? "Да" : "Нет"));
            sb.AppendLine(string.Format("Права Администратора: {0}", NativeMethods.IsRunningAsAdmin() ? "Да" : "Нет"));
            sb.AppendLine(string.Format("Автозапуск (Планировщик): {0}", taskRegistered ? "Да" : "Нет"));
            sb.AppendLine();

            sb.AppendLine("=== НАСТРОЙКИ HAPPKILLSWITCH ===");
            if (settings != null)
            {
                sb.AppendLine(string.Format("Режим отслеживания VPN: {0}", DescribeVpnMode(settings.VpnMode)));
                if (settings.VpnMode == AppSettings.VpnModeCustomProcess)
                {
                    sb.AppendLine(string.Format("  Выбранный VPN .exe: {0}", MaskSensitivePaths(settings.CustomVpnExePath ?? string.Empty)));
                }
                else if (settings.VpnMode == AppSettings.VpnModeNetworkAdapter)
                {
                    sb.AppendLine(string.Format("  Выбранный адаптер: {0}", settings.CustomAdapterName ?? string.Empty));
                }
                sb.AppendLine(string.Format("Действие при обрыве: {0}", DescribeActionMode(settings.ActionMode)));
                sb.AppendLine(string.Format("Глубокая проверка канала: {0}", settings.DeepConnectivityCheck ? "Вкл" : "Выкл"));
                sb.AppendLine(string.Format("Автоперезапуск приложений: {0}", settings.AutoRelaunch ? "Вкл" : "Выкл"));
                sb.AppendLine(string.Format("Мониторинг активен: {0}", settings.MonitoringEnabled ? "Да" : "На паузе"));
                int count = settings.TargetApps != null ? settings.TargetApps.Count : 0;
                sb.AppendLine(string.Format("Защищаемых приложений: {0}", count));
                if (settings.TargetApps != null)
                {
                    for (int i = 0; i < settings.TargetApps.Count; i++)
                    {
                        TargetApp app = settings.TargetApps[i];
                        if (app == null) continue;
                        sb.AppendLine(string.Format("  - [{0}] {1} | {2}",
                            app.Enabled ? "ВКЛ" : "ВЫКЛ",
                            app.Name,
                            MaskSensitivePaths(app.ExePath)));
                    }
                }
            }
            else
            {
                sb.AppendLine("Настройки не переданы.");
            }
            sb.AppendLine();

            sb.AppendLine("=== ПОСЛЕДНЯЯ ПРОВЕРКА VPN ===");
            if (lastCheck != null)
            {
                sb.AppendLine(string.Format("Статус: {0}", lastCheck.IsConnected ? "ПОДКЛЮЧЁН" : "ОТКЛЮЧЁН"));
                sb.AppendLine(string.Format("Код причины: {0}", lastCheck.ReasonCode ?? "UNKNOWN"));
                sb.AppendLine(string.Format("Кратко: {0}", lastCheck.Summary ?? string.Empty));
                if (!string.IsNullOrEmpty(lastCheck.DiagnosticDetail))
                {
                    sb.AppendLine(string.Format("Детали: {0}", lastCheck.DiagnosticDetail));
                }
                sb.AppendLine(string.Format("Задержка пробы: {0}", lastCheck.LatencyMs >= 0 ? (lastCheck.LatencyMs + " мс") : "н/д"));
            }
            else
            {
                sb.AppendLine("Проверка ещё не выполнялась.");
            }
            sb.AppendLine();

            AppendSafeHappRegistrySection(sb);
            AppendWindowsProxySection(sb);
            AppendRunningVpnProcessesSection(sb);
            AppendNetworkAdaptersSection(sb);

            return MaskSensitivePaths(sb.ToString());
        }

        private static void AppendSafeHappRegistrySection(StringBuilder sb)
        {
            sb.AppendLine("=== ПАРАМЕТРЫ HAPP (БЕЗОПАСНЫЕ ФЛАГИ РЕЕСТРА) ===");
            sb.AppendLine(string.Format("  AdvancedSettings\\tun = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\AdvancedSettings", "tun")));
            sb.AppendLine(string.Format("  AdvancedSettings\\systemProxy = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\AdvancedSettings", "systemProxy")));
            sb.AppendLine(string.Format("  AdvancedSettings\\tunMode = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\AdvancedSettings", "tunMode")));
            sb.AppendLine(string.Format("  AdvancedSettings\\tunProvider = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\AdvancedSettings", "tunProvider")));
            sb.AppendLine(string.Format("  allowConnectionFromLAN\\HTTPPort = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\allowConnectionFromLAN", "HTTPPort")));
            sb.AppendLine(string.Format("  allowConnectionFromLAN\\Socks5Port = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\allowConnectionFromLAN", "Socks5Port")));
            sb.AppendLine(string.Format("  ProxyAuth\\httpAuthMode = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\ProxyAuth", "httpAuthMode")));
            sb.AppendLine(string.Format("  ProxyAuth\\socksAuthMode = {0}", ReadRegValueSafe(@"Software\Happ\OrganizationDefaults\Preferences\ProxyAuth", "socksAuthMode")));
            sb.AppendLine();
        }

        private static void AppendWindowsProxySection(StringBuilder sb)
        {
            sb.AppendLine("=== СИСТЕМНЫЙ ПРОКСИ WINDOWS ===");
            string enableVal = ReadRegValueSafe(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyEnable");
            string serverVal = ReadRegValueSafe(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyServer");
            string maskedServer = MaskProxyServerIfExternal(serverVal);
            int httpPort = VpnMonitor.ReadHappHttpPort();
            int socksPort = VpnMonitor.ReadHappSocksPort();
            sb.AppendLine(string.Format("  ProxyEnable = {0}", enableVal));
            sb.AppendLine(string.Format("  ProxyServer = {0}", maskedServer));
            sb.AppendLine(string.Format("  TCP 127.0.0.1:{0} (HTTP) слушает = {1}", httpPort, VpnMonitor.CanConnectLocalPort(httpPort, 150) ? "Да" : "Нет"));
            sb.AppendLine(string.Format("  TCP 127.0.0.1:{0} (SOCKS5) слушает = {1}", socksPort, VpnMonitor.CanConnectLocalPort(socksPort, 150) ? "Да" : "Нет"));
            sb.AppendLine();
        }

        private static string MaskProxyServerIfExternal(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw == "<нет>")
            {
                return raw;
            }
            string lower = raw.ToLowerInvariant();
            if (lower.Contains("127.0.0.1") || lower.Contains("localhost"))
            {
                return raw;
            }
            return "<EXTERNAL_PROXY>";
        }

        private static void AppendRunningVpnProcessesSection(StringBuilder sb)
        {
            sb.AppendLine("=== ЗАПУЩЕННЫЕ VPN-ПРОЦЕССЫ ===");
            int found = 0;
            Process[] procs = Process.GetProcesses();
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        string pname = p.ProcessName;
                        bool matched = false;
                        for (int k = 0; k < KnownVpnProcessNames.Length; k++)
                        {
                            if (string.Equals(pname, KnownVpnProcessNames[k], StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }
                        if (!matched)
                        {
                            continue;
                        }
                        string path = NativeMethods.TryGetProcessPath(p);
                        bool inHappDir = !string.IsNullOrEmpty(path) &&
                                         path.IndexOf("\\Happ\\", StringComparison.OrdinalIgnoreCase) >= 0;
                        sb.AppendLine(string.Format("  - {0}.exe (PID {1}, inHappDir={2})",
                            pname,
                            p.Id,
                            inHappDir ? "Да" : "Нет"));
                        found++;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            catch
            {
            }

            if (found == 0)
            {
                sb.AppendLine("  (известных VPN-процессов не обнаружено)");
            }
            sb.AppendLine();
        }

        private static void AppendNetworkAdaptersSection(StringBuilder sb)
        {
            sb.AppendLine("=== СЕТЕВЫЕ АДАПТЕРЫ WINDOWS (БЕЗ IP-АДРЕСОВ) ===");
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }
                    sb.AppendLine(string.Format("  - {0} | {1} | {2} | {3}",
                        nic.Name,
                        nic.OperationalStatus,
                        nic.NetworkInterfaceType,
                        nic.Description));
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  (ошибка чтения адаптеров: " + ex.Message + ")");
            }
            sb.AppendLine();
        }

        public static string BuildFullExportText(AppSettings settings, VpnCheckResult lastCheck, IList<string> fallbackUiLogs)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(BuildDiagnosticSnapshot(settings, lastCheck, "Экспорт диагностики пользователем"));
            sb.AppendLine("=== ИСТОРИЯ ЖУРНАЛА (happkillswitch.log) ===");

            string fileContent = ReadLogFileTail(MaxExportLogBytes);
            if (!string.IsNullOrEmpty(fileContent))
            {
                sb.AppendLine(fileContent.TrimEnd());
            }
            else if (fallbackUiLogs != null && fallbackUiLogs.Count > 0)
            {
                for (int i = 0; i < fallbackUiLogs.Count; i++)
                {
                    sb.AppendLine(fallbackUiLogs[i]);
                }
            }
            else
            {
                sb.AppendLine("(журнал пуст)");
            }

            return MaskSensitivePaths(sb.ToString());
        }

        private static string ReadLogFileTail(int maxBytes)
        {
            try
            {
                string path = GetLogFilePath();
                byte[] data;
                lock (FileLock)
                {
                    if (!File.Exists(path))
                    {
                        return string.Empty;
                    }
                    data = File.ReadAllBytes(path);
                }

                if (data.Length == 0)
                {
                    return string.Empty;
                }

                if (data.Length <= maxBytes)
                {
                    return Encoding.UTF8.GetString(data);
                }

                int start = data.Length - maxBytes;
                while (start < data.Length && data[start] != (byte)'\n')
                {
                    start++;
                }
                if (start < data.Length)
                {
                    start++;
                }
                return "...(показан хвост файла)..." + Environment.NewLine +
                       Encoding.UTF8.GetString(data, start, data.Length - start);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadRegValueSafe(string subKey, string valueName)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (key == null)
                    {
                        return "<нет>";
                    }
                    object val = key.GetValue(valueName);
                    return val != null ? val.ToString() : "<нет>";
                }
            }
            catch
            {
                return "<ошибка чтения>";
            }
        }

        private static string DescribeVpnMode(int mode)
        {
            if (mode == AppSettings.VpnModeHappAuto) return "HAPP — Автоопределение";
            if (mode == AppSettings.VpnModeCustomProcess) return "Другая VPN-программа (.exe)";
            if (mode == AppSettings.VpnModeNetworkAdapter) return "Сетевой VPN-адаптер";
            return "Неизвестно (" + mode + ")";
        }

        private static string DescribeActionMode(int mode)
        {
            if (mode == AppSettings.ActionKillProcess) return "Закрывать процесс без VPN";
            if (mode == AppSettings.ActionFirewallBlock) return "Блокировать в Брандмауэре Windows";
            if (mode == AppSettings.ActionKillAndFirewall) return "Закрывать + Брандмауэр Windows";
            return "Неизвестно (" + mode + ")";
        }
    }
}
