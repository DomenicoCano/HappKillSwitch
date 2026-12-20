using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace HappKillSwitch
{
    internal sealed class Enforcer
    {
        private const string FirewallGroup = "HappKillSwitch";
        private const string FirewallPrefix = "HappKillSwitch_";

        private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer",
            "svchost",
            "csrss",
            "winlogon",
            "lsass",
            "services",
            "smss",
            "wininit",
            "dwm",
            "system",
            "idle",
            "taskmgr",
            "happ",
            "happd",
            "xray",
            "sing-box",
            "tun2proxy-bin",
            "happkillswitch"
        };

        private readonly HashSet<string> _killedByUsPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _firewallRulesActive = false;

        public Action<string> OnLog { get; set; }

        public bool FirewallRulesActive
        {
            get { return _firewallRulesActive; }
        }

        public static bool IsProtectedExe(string exePathOrName)
        {
            if (string.IsNullOrEmpty(exePathOrName))
            {
                return true;
            }
            string name = Path.GetFileNameWithoutExtension(exePathOrName.Trim());
            return ProtectedProcessNames.Contains(name);
        }

        public int EnforceBlockedState(AppSettings settings)
        {
            return EnforceBlockedState(settings, "VPN отключён");
        }

        public int EnforceBlockedState(AppSettings settings, string reasonText)
        {
            if (settings == null || settings.TargetApps == null)
            {
                return 0;
            }

            List<TargetApp> activeTargets = GetEnabledValidTargets(settings.TargetApps);
            int killedCount = 0;

            if (settings.ActionMode == AppSettings.ActionKillProcess ||
                settings.ActionMode == AppSettings.ActionKillAndFirewall)
            {
                killedCount = KillMatchingProcesses(activeTargets, reasonText);
            }

            if (settings.ActionMode == AppSettings.ActionFirewallBlock ||
                settings.ActionMode == AppSettings.ActionKillAndFirewall)
            {
                if (!_firewallRulesActive)
                {
                    ApplyFirewallBlocks(activeTargets, reasonText);
                }
            }
            else if (_firewallRulesActive)
            {
                RemoveAllFirewallBlocks();
            }

            return killedCount;
        }

        public void EnforceAllowedState(AppSettings settings, bool vpnJustRecovered)
        {
            if (_firewallRulesActive)
            {
                RemoveAllFirewallBlocks();
            }

            if (vpnJustRecovered && settings != null && settings.AutoRelaunch)
            {
                RelaunchKilledApps(settings.TargetApps);
            }
            else if (vpnJustRecovered)
            {
                _killedByUsPaths.Clear();
            }
        }

        public void ClearAllBlocks()
        {
            RemoveAllFirewallBlocks();
            _killedByUsPaths.Clear();
        }

        public int KillMatchingProcesses(IList<TargetApp> targets)
        {
            return KillMatchingProcesses(targets, "VPN отключён");
        }

        public int KillMatchingProcesses(IList<TargetApp> targets, string reasonText)
        {
            if (targets == null || targets.Count == 0)
            {
                return 0;
            }

            int killed = 0;
            int myPid = Process.GetCurrentProcess().Id;
            Process[] procs = Process.GetProcesses();
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        if (p.Id == myPid || p.Id <= 4)
                        {
                            continue;
                        }
                        if (ProtectedProcessNames.Contains(p.ProcessName))
                        {
                            continue;
                        }

                        string procPath = NativeMethods.TryGetProcessPath(p);
                        for (int t = 0; t < targets.Count; t++)
                        {
                            TargetApp app = targets[t];
                            if (!app.Enabled || IsProtectedExe(app.ExePath))
                            {
                                continue;
                            }

                            if (IsProcessMatch(p, procPath, app.ExePath))
                            {
                                string displayName = string.IsNullOrEmpty(app.Name)
                                    ? Path.GetFileName(app.ExePath)
                                    : app.Name;

                                p.Kill();
                                killed++;

                                if (!string.IsNullOrEmpty(app.ExePath) && File.Exists(app.ExePath))
                                {
                                    _killedByUsPaths.Add(app.ExePath);
                                }
                                else if (!string.IsNullOrEmpty(procPath) && File.Exists(procPath))
                                {
                                    _killedByUsPaths.Add(procPath);
                                }

                                Log(string.Format("Остановлен процесс: {0} (PID {1}) | Причина: {2}",
                                    displayName,
                                    p.Id,
                                    string.IsNullOrEmpty(reasonText) ? "VPN отключён" : reasonText));
                                break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log(string.Format("Не удалось остановить {0}: {1}", p.ProcessName, ex.Message));
                    }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Dispose(); } catch { }
                }
            }

            return killed;
        }

        private void RelaunchKilledApps(IList<TargetApp> targets)
        {
            if (_killedByUsPaths.Count == 0)
            {
                return;
            }

            List<string> toLaunch = new List<string>(_killedByUsPaths);
            _killedByUsPaths.Clear();

            for (int i = 0; i < toLaunch.Count; i++)
            {
                string path = toLaunch[i];
                if (!File.Exists(path) || IsProtectedExe(path))
                {
                    continue;
                }

                if (!IsAppEnabledInList(path, targets))
                {
                    continue;
                }

                if (IsProcessRunningByPath(path))
                {
                    continue;
                }

                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = path;
                    psi.WorkingDirectory = Path.GetDirectoryName(path);
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    Log(string.Format("Перезапущено после восстановления VPN: {0}", Path.GetFileName(path)));
                }
                catch (Exception ex)
                {
                    Log(string.Format("Не удалось перезапустить {0}: {1}", Path.GetFileName(path), ex.Message));
                }
            }
        }

        public bool ApplyFirewallBlocks(IList<TargetApp> targets)
        {
            return ApplyFirewallBlocks(targets, "VPN отключён");
        }

        public bool ApplyFirewallBlocks(IList<TargetApp> targets, string reasonText)
        {
            if (targets == null || targets.Count == 0)
            {
                return false;
            }

            if (!NativeMethods.IsRunningAsAdmin())
            {
                Log("Брандмауэр: требуются права Администратора для создания правил блокировки.");
                return false;
            }

            try
            {
                Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                if (policyType == null)
                {
                    Log("Не найден интерфейс Windows Firewall (HNetCfg.FwPolicy2).");
                    return false;
                }

                dynamic policy = Activator.CreateInstance(policyType);
                dynamic rules = policy.Rules;
                Type ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule");

                int created = 0;
                List<string> blockedNames = new List<string>();
                for (int i = 0; i < targets.Count; i++)
                {
                    TargetApp app = targets[i];
                    if (!app.Enabled || string.IsNullOrEmpty(app.ExePath) || IsProtectedExe(app.ExePath))
                    {
                        continue;
                    }

                    string hash = ShortHash(app.ExePath.ToLowerInvariant());
                    string outName = FirewallPrefix + "Out_" + hash;
                    string inName = FirewallPrefix + "In_" + hash;

                    EnsureBlockRule(rules, ruleType, outName, app.ExePath, 2); // Outbound
                    EnsureBlockRule(rules, ruleType, inName, app.ExePath, 1);  // Inbound
                    blockedNames.Add(string.IsNullOrEmpty(app.Name) ? Path.GetFileName(app.ExePath) : app.Name);
                    created++;
                }

                _firewallRulesActive = created > 0;
                if (created > 0)
                {
                    Log(string.Format("Брандмауэр: заблокирован интернет для {0} прилож. ({1}) | Причина: {2}",
                        created,
                        string.Join(", ", blockedNames.ToArray()),
                        string.IsNullOrEmpty(reasonText) ? "VPN отключён" : reasonText));
                }
                return true;
            }
            catch (Exception ex)
            {
                Log("Ошибка Брандмауэра: " + ex.Message);
                return false;
            }
        }

        public void RemoveAllFirewallBlocks()
        {
            if (!NativeMethods.IsRunningAsAdmin())
            {
                _firewallRulesActive = false;
                return;
            }

            try
            {
                Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                if (policyType == null)
                {
                    _firewallRulesActive = false;
                    return;
                }

                dynamic policy = Activator.CreateInstance(policyType);
                dynamic rules = policy.Rules;

                List<string> toRemove = new List<string>();
                foreach (dynamic rule in rules)
                {
                    try
                    {
                        string name = rule.Name as string;
                        string grp = rule.Grouping as string;
                        if ((!string.IsNullOrEmpty(name) && name.StartsWith(FirewallPrefix, StringComparison.OrdinalIgnoreCase)) ||
                            string.Equals(grp, FirewallGroup, StringComparison.OrdinalIgnoreCase))
                        {
                            toRemove.Add(name);
                        }
                    }
                    catch
                    {
                    }
                }

                for (int i = 0; i < toRemove.Count; i++)
                {
                    try
                    {
                        rules.Remove(toRemove[i]);
                    }
                    catch
                    {
                    }
                }

                if (toRemove.Count > 0)
                {
                    Log(string.Format("Брандмауэр: снято {0} правил(а) блокировки.", toRemove.Count));
                }
            }
            catch (Exception ex)
            {
                Log("Ошибка при снятии правил Брандмауэра: " + ex.Message);
            }
            finally
            {
                _firewallRulesActive = false;
            }
        }

        private static void EnsureBlockRule(dynamic rules, Type ruleType, string ruleName, string exePath, int direction)
        {
            try
            {
                dynamic existing = rules.Item(ruleName);
                if (existing != null)
                {
                    existing.Enabled = true;
                    return;
                }
            }
            catch
            {
            }

            dynamic rule = Activator.CreateInstance(ruleType);
            rule.Name = ruleName;
            rule.Description = "HappKillSwitch: block traffic without VPN";
            rule.Grouping = FirewallGroup;
            rule.ApplicationName = exePath;
            rule.Direction = direction; // 1 = In, 2 = Out
            rule.Action = 0;            // NET_FW_ACTION_BLOCK
            rule.Profiles = 0x7FFFFFFF; // All profiles
            rule.Enabled = true;
            rules.Add(rule);
        }

        private static List<TargetApp> GetEnabledValidTargets(IList<TargetApp> apps)
        {
            List<TargetApp> result = new List<TargetApp>();
            if (apps == null)
            {
                return result;
            }
            for (int i = 0; i < apps.Count; i++)
            {
                TargetApp app = apps[i];
                if (app != null && app.Enabled && !string.IsNullOrEmpty(app.ExePath) && !IsProtectedExe(app.ExePath))
                {
                    result.Add(app);
                }
            }
            return result;
        }

        private static bool IsProcessMatch(Process proc, string procPath, string targetExePath)
        {
            if (string.IsNullOrEmpty(targetExePath))
            {
                return false;
            }

            string trimmed = targetExePath.Trim();
            if (!string.IsNullOrEmpty(procPath))
            {
                if (string.Equals(procPath, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            bool hasDir = trimmed.IndexOf('\\') >= 0 || trimmed.IndexOf('/') >= 0;
            if (!hasDir)
            {
                string targetName = Path.GetFileNameWithoutExtension(trimmed);
                if (string.Equals(proc.ProcessName, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsAppEnabledInList(string path, IList<TargetApp> targets)
        {
            if (targets == null)
            {
                return false;
            }
            for (int i = 0; i < targets.Count; i++)
            {
                TargetApp app = targets[i];
                if (app != null && app.Enabled &&
                    string.Equals(app.ExePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsProcessRunningByPath(string path)
        {
            Process[] procs = Process.GetProcesses();
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string pPath = NativeMethods.TryGetProcessPath(procs[i]);
                        if (!string.IsNullOrEmpty(pPath) &&
                            string.Equals(pPath, path, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Dispose(); } catch { }
                }
            }
            return false;
        }

        private static string ShortHash(string input)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                StringBuilder sb = new StringBuilder(10);
                for (int i = 0; i < 5; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private void Log(string message)
        {
            Action<string> handler = OnLog;
            if (handler != null)
            {
                handler(message);
            }
        }
    }
}
