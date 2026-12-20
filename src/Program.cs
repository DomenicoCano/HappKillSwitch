using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml;

namespace HappKillSwitch
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\HappKillSwitch_SingleInstance_Mutex";

        [STAThread]
        private static int Main(string[] args)
        {
            string exeStem = Path.GetFileNameWithoutExtension(Application.ExecutablePath);
            if (string.Equals(exeStem, "DummyTargetApp", StringComparison.OrdinalIgnoreCase))
            {
                Thread.Sleep(60000);
                return 0;
            }

            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], "--dummy-target", StringComparison.OrdinalIgnoreCase))
                {
                    Thread.Sleep(60000);
                    return 0;
                }

                if (string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
                {
                    string reportPath = args.Length > 1 ? args[1] : null;
                    return RunSelfTest(reportPath);
                }

                if (string.Equals(args[0], "--demo-screenshots", StringComparison.OrdinalIgnoreCase))
                {
                    string outDir = args.Length > 1 ? args[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "docs");
                    return RunDemoScreenshots(outDir);
                }

                if (string.Equals(args[0], "--disable-autostart-only", StringComparison.OrdinalIgnoreCase))
                {
                    string err;
                    return AppConfig.UnregisterElevatedAutoStartTask(out err) ? 0 : 1;
                }

                if (string.Equals(args[0], "--install-to-and-autostart", StringComparison.OrdinalIgnoreCase) && args.Length > 1)
                {
                    return RunInstallAndAutostart(args[1]);
                }
            }

            bool enableAutostartRestart = false;
            bool startMinimized = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--enable-autostart-restart", StringComparison.OrdinalIgnoreCase))
                    {
                        enableAutostartRestart = true;
                    }
                    else if (string.Equals(args[i], "--minimized", StringComparison.OrdinalIgnoreCase))
                    {
                        startMinimized = true;
                    }
                }
            }

            try
            {
                NativeMethods.SetProcessDPIAware();
            }
            catch
            {
            }

            Mutex mutex = null;
            bool createdNew = false;
            try
            {
                int attempts = enableAutostartRestart ? 20 : 1;
                for (int a = 0; a < attempts; a++)
                {
                    mutex = new Mutex(true, SingleInstanceMutexName, out createdNew);
                    if (createdNew)
                    {
                        break;
                    }
                    mutex.Dispose();
                    mutex = null;
                    if (a + 1 < attempts)
                    {
                        Thread.Sleep(200);
                    }
                }

                if (!createdNew)
                {
                    ActivateExistingWindow();
                    return 0;
                }

                if (enableAutostartRestart && NativeMethods.IsRunningAsAdmin())
                {
                    string err;
                    AppConfig.RegisterElevatedAutoStartTask(Application.ExecutablePath, out err);
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (MainForm form = new MainForm(startMinimized))
                {
                    Application.Run(form);
                }
            }
            finally
            {
                if (mutex != null)
                {
                    if (createdNew)
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                    mutex.Dispose();
                }
            }

            return 0;
        }

        private static int RunInstallAndAutostart(string destPath)
        {
            if (string.IsNullOrEmpty(destPath))
            {
                return 1;
            }

            int myPid = Process.GetCurrentProcess().Id;
            Process[] procs = Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName);
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    if (p.Id != myPid)
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }

            if (!string.Equals(Application.ExecutablePath, destPath, StringComparison.OrdinalIgnoreCase))
            {
                string destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                bool copied = false;
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    try
                    {
                        File.Copy(Application.ExecutablePath, destPath, true);
                        copied = true;
                        break;
                    }
                    catch
                    {
                        Thread.Sleep(250);
                    }
                }
                if (!copied)
                {
                    return 2;
                }
            }

            string err;
            if (!AppConfig.RegisterElevatedAutoStartTask(destPath, out err))
            {
                return 3;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = destPath;
                psi.WorkingDirectory = Path.GetDirectoryName(destPath);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
            }

            return 0;
        }

        private static void ActivateExistingWindow()
        {
            try
            {
                int currentPid = Process.GetCurrentProcess().Id;
                Process[] procs = Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName);
                for (int i = 0; i < procs.Length; i++)
                {
                    if (procs[i].Id != currentPid && procs[i].MainWindowHandle != IntPtr.Zero)
                    {
                        NativeMethods.ShowWindow(procs[i].MainWindowHandle, NativeMethods.SW_RESTORE);
                        NativeMethods.SetForegroundWindow(procs[i].MainWindowHandle);
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        private static int RunSelfTest(string reportPath)
        {
            List<string> lines = new List<string>();
            bool allPass = true;

            try
            {
                NativeMethods.SetProcessDPIAware();
            }
            catch
            {
            }

            // Test 1: Live HAPP Monitor + Tailscale non-confusion
            try
            {
                VpnMonitor mon = new VpnMonitor();
                AppSettings s = new AppSettings();
                s.VpnMode = AppSettings.VpnModeHappAuto;
                s.DeepConnectivityCheck = false; // fast deterministic local check first
                VpnCheckResult res = mon.CheckVpn(s);
                string tun = VpnMonitor.FindHappTunAdapter();
                bool tailscaleIgnored = (tun == null || tun.IndexOf("tailscale", StringComparison.OrdinalIgnoreCase) < 0);

                if (res.IsConnected && tailscaleIgnored)
                {
                    lines.Add(string.Format("[PASS] Live HAPP Monitor: {0} (TUN={1})", res.Summary, tun ?? "none"));
                }
                else
                {
                    allPass = false;
                    lines.Add(string.Format("[FAIL] Live HAPP Monitor: IsConnected={0}, Summary={1}, TUN={2}",
                        res.IsConnected, res.Summary, tun ?? "none"));
                }
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] Live HAPP Monitor threw: " + ex.Message);
            }

            // Test 2: Config Serialization with Cyrillic paths
            string tempDir = Path.Combine(Path.GetTempPath(), "HappKillSwitch_Test_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string cfgPath = Path.Combine(tempDir, "settings_тест.json");
                AppSettings orig = new AppSettings();
                orig.VpnMode = AppSettings.VpnModeCustomProcess;
                orig.CustomVpnExePath = @"C:\Программы\VPN\client.exe";
                orig.ActionMode = AppSettings.ActionKillProcess;
                orig.AutoRelaunch = true;
                TargetApp ta = new TargetApp();
                ta.Name = "Тестовая программа";
                ta.ExePath = @"C:\Игры и Софт\app.exe";
                ta.Enabled = true;
                orig.TargetApps.Add(ta);

                AppConfig.SaveTo(orig, cfgPath);
                AppSettings reloaded = AppConfig.LoadFrom(cfgPath);

                if (reloaded.VpnMode == orig.VpnMode &&
                    reloaded.CustomVpnExePath == orig.CustomVpnExePath &&
                    reloaded.TargetApps.Count == 1 &&
                    reloaded.TargetApps[0].Name == ta.Name &&
                    reloaded.TargetApps[0].ExePath == ta.ExePath)
                {
                    lines.Add("[PASS] Config Serialization: JSON roundtrip with Cyrillic paths succeeded.");
                }
                else
                {
                    allPass = false;
                    lines.Add("[FAIL] Config Serialization: reloaded values did not match.");
                }
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] Config Serialization threw: " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }

            // Test 3: Process Enumeration
            try
            {
                List<PickedAppItem> running = ProcessPickerForm.EnumerateRunningApps(false);
                if (running.Count > 0)
                {
                    lines.Add(string.Format("[PASS] Process Enumeration: found {0} unique non-protected user executables.", running.Count));
                }
                else
                {
                    allPass = false;
                    lines.Add("[FAIL] Process Enumeration: found 0 processes.");
                }
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] Process Enumeration threw: " + ex.Message);
            }

            // Test 4: Kill Switch Enforcement & Block-While-Down + Auto-Relaunch
            // Use a copied dummy exe with a non-protected filename so ProtectedProcessNames doesn't block it
            string dummyDir = Path.Combine(Path.GetTempPath(), "HappKillSwitch_Dummy_" + Guid.NewGuid().ToString("N"));
            string dummyExe = Path.Combine(dummyDir, "DummyTargetApp.exe");
            Process spawned = null;
            Process secondSpawn = null;
            try
            {
                Directory.CreateDirectory(dummyDir);
                File.Copy(Application.ExecutablePath, dummyExe, true);

                VpnMonitor testMon = new VpnMonitor();
                Enforcer enforcer = new Enforcer();

                AppSettings testCfg = new AppSettings();
                testCfg.VpnMode = AppSettings.VpnModeCustomProcess;
                testCfg.CustomVpnExePath = "nonexistent_vpn_12345.exe";
                testCfg.ActionMode = AppSettings.ActionKillProcess;
                testCfg.AutoRelaunch = true;
                TargetApp dummyTarget = new TargetApp();
                dummyTarget.Name = "DummyTargetApp";
                dummyTarget.ExePath = dummyExe;
                dummyTarget.Enabled = true;
                testCfg.TargetApps.Add(dummyTarget);

                // Spawn first dummy
                spawned = Process.Start(dummyExe, "--dummy-target");
                Thread.Sleep(250);

                VpnCheckResult downCheck = testMon.CheckVpn(testCfg);
                int killed1 = 0;
                if (!downCheck.IsConnected)
                {
                    killed1 = enforcer.EnforceBlockedState(testCfg);
                }
                bool firstKilled = spawned.WaitForExit(1500);

                // Spawn second dummy while VPN is still down (block-while-down test)
                secondSpawn = Process.Start(dummyExe, "--dummy-target");
                Thread.Sleep(250);
                int killed2 = enforcer.EnforceBlockedState(testCfg);
                bool secondKilled = secondSpawn.WaitForExit(1500);

                // Simulate VPN recovery by pointing CustomProcess to current HappKillSwitch.exe
                testCfg.CustomVpnExePath = Application.ExecutablePath;
                VpnCheckResult upCheck = testMon.CheckVpn(testCfg);
                if (upCheck.IsConnected)
                {
                    enforcer.EnforceAllowedState(testCfg, true);
                }

                // Wait briefly for relaunched DummyTargetApp.exe
                Thread.Sleep(400);
                Process[] relaunched = Process.GetProcessesByName("DummyTargetApp");
                bool relaunchedOk = relaunched.Length > 0;
                for (int i = 0; i < relaunched.Length; i++)
                {
                    try { relaunched[i].Kill(); relaunched[i].WaitForExit(1000); relaunched[i].Dispose(); } catch { }
                }

                if (!downCheck.IsConnected && killed1 >= 1 && firstKilled &&
                    killed2 >= 1 && secondKilled && upCheck.IsConnected && relaunchedOk)
                {
                    lines.Add("[PASS] Kill Switch Enforcement: killed on drop, blocked relaunch while down, and auto-restarted on VPN recovery.");
                }
                else
                {
                    allPass = false;
                    lines.Add(string.Format(
                        "[FAIL] Kill Switch Enforcement: down={0}, k1={1}, exit1={2}, k2={3}, exit2={4}, up={5}, relaunched={6}",
                        !downCheck.IsConnected, killed1, firstKilled, killed2, secondKilled, upCheck.IsConnected, relaunchedOk));
                }
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] Kill Switch Enforcement threw: " + ex.Message);
            }
            finally
            {
                try { if (spawned != null && !spawned.HasExited) spawned.Kill(); } catch { }
                try { if (secondSpawn != null && !secondSpawn.HasExited) secondSpawn.Kill(); } catch { }
                try
                {
                    Process[] leftovers = Process.GetProcessesByName("DummyTargetApp");
                    for (int i = 0; i < leftovers.Length; i++)
                    {
                        try { leftovers[i].Kill(); leftovers[i].WaitForExit(1000); leftovers[i].Dispose(); } catch { }
                    }
                }
                catch { }
                try { Directory.Delete(dummyDir, true); } catch { }
            }

            // Test 5: UI Form Instantiation
            try
            {
                Application.EnableVisualStyles();
                using (MainForm mf = new MainForm(true))
                {
                    mf.CreateControl();
                }
                using (ProcessPickerForm pf = new ProcessPickerForm(true, true, false, "Test"))
                {
                    pf.CreateControl();
                }
                lines.Add("[PASS] UI Form Instantiation: MainForm and ProcessPickerForm initialized cleanly.");
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] UI Form Instantiation threw: " + ex.Message);
            }

            // Test 6: Task Scheduler Autostart XML & Query
            try
            {
                string taskXml = AppConfig.BuildElevatedTaskXml(@"C:\Тест & Папка\HappKillSwitch.exe", "S-1-5-21-1000");
                XmlDocument doc = new XmlDocument();
                doc.LoadXml(taskXml);
                string regPath;
                AppConfig.IsElevatedTaskRegistered(out regPath);

                if (taskXml.Contains("<RunLevel>HighestAvailable</RunLevel>") &&
                    taskXml.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>") &&
                    taskXml.Contains("<Arguments>--minimized</Arguments>"))
                {
                    lines.Add("[PASS] Task Scheduler Autostart XML & Query: valid HighestAvailable XML and non-throwing Schedule.Service query.");
                }
                else
                {
                    allPass = false;
                    lines.Add("[FAIL] Task Scheduler Autostart XML & Query: missing expected XML elements.");
                }
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] Task Scheduler Autostart XML & Query threw: " + ex.Message);
            }

            // Test 7: Diagnostic Logger & Path Masking
            try
            {
                string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string maskedSample = DiagnosticLogger.MaskSensitivePaths(userProf + @"\Desktop\app.exe");
                VpnCheckResult fakeFail = new VpnCheckResult();
                fakeFail.IsConnected = false;
                fakeFail.ReasonCode = "HAPP_PROBE_FAILED";
                fakeFail.Summary = "Тестовый сбой канала";
                fakeFail.DiagnosticDetail = "Proxy 127.0.0.1:10809 -> Timeout";
                AppSettings diagSettings = new AppSettings();
                TargetApp dApp = new TargetApp();
                dApp.Name = "DemoApp";
                dApp.ExePath = userProf + @"\Desktop\demo.exe";
                dApp.Enabled = true;
                diagSettings.TargetApps.Add(dApp);

                string snap = DiagnosticLogger.BuildDiagnosticSnapshot(diagSettings, fakeFail, "SelfTest");
                bool userHidden = string.IsNullOrEmpty(Environment.UserName) ||
                                  Environment.UserName.Length < 2 ||
                                  (maskedSample.Contains("<USER>") &&
                                   maskedSample.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 &&
                                   snap.IndexOf(@"\Users\" + Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0);

                if (userHidden &&
                    snap.Contains("HAPP_PROBE_FAILED") &&
                    snap.Contains("СЕТЕВЫЕ АДАПТЕРЫ WINDOWS"))
                {
                    lines.Add("[PASS] Diagnostic Logger & Path Masking: snapshot generated and user profile path masked as <USER>.");
                }
                else
                {
                    allPass = false;
                    lines.Add("[FAIL] Diagnostic Logger & Path Masking: missing expected sections or path not masked.");
                }
            }
            catch (Exception ex)
            {
                allPass = false;
                lines.Add("[FAIL] Diagnostic Logger & Path Masking threw: " + ex.Message);
            }

            string output = string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine;
            if (!string.IsNullOrEmpty(reportPath))
            {
                File.WriteAllText(reportPath, output, new UTF8Encoding(false));
            }
            return allPass ? 0 : 1;
        }

        private static int RunDemoScreenshots(string outDir)
        {
            try
            {
                NativeMethods.SetProcessDPIAware();
            }
            catch
            {
            }

            List<TargetApp> demoApps = new List<TargetApp>();
            TargetApp app1 = new TargetApp();
            app1.Name = "Браузер (пример)";
            app1.ExePath = @"C:\Programs\Browser\browser.exe";
            app1.Enabled = true;
            demoApps.Add(app1);

            TargetApp app2 = new TargetApp();
            app2.Name = "Торрент-клиент (пример)";
            app2.ExePath = @"C:\Programs\TorrentClient\client.exe";
            app2.Enabled = true;
            demoApps.Add(app2);

            TargetApp app3 = new TargetApp();
            app3.Name = "Онлайн-игра (пример)";
            app3.ExePath = @"C:\Games\OnlineApp\game.exe";
            app3.Enabled = true;
            demoApps.Add(app3);

            // 1. Active VPN screenshot
            AppSettings sActive = new AppSettings();
            sActive.VpnMode = AppSettings.VpnModeHappAuto;
            sActive.DeepConnectivityCheck = true;
            sActive.ActionMode = AppSettings.ActionKillProcess;
            sActive.AutoRelaunch = true;
            sActive.MinimizeToTrayOnClose = true;
            sActive.TargetApps = demoApps;

            VpnCheckResult cActive = new VpnCheckResult();
            cActive.IsConnected = true;
            cActive.LatencyMs = 42;
            cActive.Summary = "HAPP активен • xray.exe • прокси 127.0.0.1:••••• • 42 мс";

            string[] logsActive = new string[]
            {
                "[18:20:02] Запущено (v1.2.0) в обычном режиме (режим закрытия процессов работает без прав админа).",
                "[18:20:03] VPN подключён: HAPP активен • xray.exe • прокси 127.0.0.1:•••••",
                "[18:20:07] Проверка канала через туннель HAPP: ОК (42 мс)."
            };

            using (MainForm f1 = new MainForm(sActive, cActive, logsActive, false))
            {
                NativeMethods.SaveFormScreenshot(f1, Path.Combine(outDir, "screenshot-active.png"), 0);
            }

            // 2. Blocked / VPN dropped screenshot
            AppSettings sBlocked = new AppSettings();
            sBlocked.VpnMode = AppSettings.VpnModeHappAuto;
            sBlocked.DeepConnectivityCheck = true;
            sBlocked.ActionMode = AppSettings.ActionKillAndFirewall;
            sBlocked.AutoRelaunch = true;
            sBlocked.MinimizeToTrayOnClose = true;
            sBlocked.TargetApps = demoApps;

            VpnCheckResult cBlocked = new VpnCheckResult();
            cBlocked.IsConnected = false;
            cBlocked.Summary = "HAPP отключён (ядро xray / sing-box / tun2proxy не запущено)";

            string[] logsBlocked = new string[]
            {
                "[18:24:11] Запущено (v1.2.0) с правами Администратора (доступны все режимы защиты).",
                "[18:24:15] ВНИМАНИЕ — VPN ОТКЛЮЧЁН [HAPP_NO_ENGINE]: HAPP отключён (ядро xray / sing-box / tun2proxy не запущено)",
                "[18:24:15] Подробности проверки: Не найдены процессы ядра (xray.exe / sing-box.exe / tun2proxy-bin.exe).",
                "[18:24:15] Остановлен процесс: Торрент-клиент (пример) (PID 4120) | Причина: HAPP_NO_ENGINE",
                "[18:24:15] Брандмауэр: заблокирован интернет для 3 прилож. | Причина: HAPP_NO_ENGINE"
            };

            using (MainForm f2 = new MainForm(sBlocked, cBlocked, logsBlocked, false))
            {
                NativeMethods.SaveFormScreenshot(f2, Path.Combine(outDir, "screenshot-blocked.png"), 0);
            }

            // 3. Process picker screenshot
            List<PickedAppItem> pickerItems = new List<PickedAppItem>();
            PickedAppItem p1 = new PickedAppItem();
            p1.DisplayName = "Браузер (пример)";
            p1.ProcessName = "browser.exe (x4)";
            p1.ExePath = @"C:\Programs\Browser\browser.exe";
            p1.HasWindow = true;
            pickerItems.Add(p1);

            PickedAppItem p2 = new PickedAppItem();
            p2.DisplayName = "Торрент-клиент (пример)";
            p2.ProcessName = "client.exe";
            p2.ExePath = @"C:\Programs\TorrentClient\client.exe";
            p2.HasWindow = true;
            pickerItems.Add(p2);

            PickedAppItem p3 = new PickedAppItem();
            p3.DisplayName = "Мессенджер (пример)";
            p3.ProcessName = "messenger.exe";
            p3.ExePath = @"C:\Programs\Messenger\messenger.exe";
            p3.HasWindow = true;
            pickerItems.Add(p3);

            PickedAppItem p4 = new PickedAppItem();
            p4.DisplayName = "Онлайн-игра (пример)";
            p4.ProcessName = "game.exe";
            p4.ExePath = @"C:\Games\OnlineApp\game.exe";
            p4.HasWindow = true;
            pickerItems.Add(p4);

            PickedAppItem p5 = new PickedAppItem();
            p5.DisplayName = "Медиаплеер (пример)";
            p5.ProcessName = "player.exe";
            p5.ExePath = @"C:\Programs\MediaPlayer\player.exe";
            p5.HasWindow = true;
            pickerItems.Add(p5);

            using (ProcessPickerForm f3 = new ProcessPickerForm(pickerItems))
            {
                NativeMethods.SaveFormScreenshot(f3, Path.Combine(outDir, "screenshot-picker.png"), 0);
            }

            return 0;
        }
    }
}
