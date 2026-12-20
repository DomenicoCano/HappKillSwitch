using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Win32;

namespace HappKillSwitch
{
    internal sealed class VpnCheckResult
    {
        public bool IsConnected { get; set; }
        public string ReasonCode { get; set; }
        public string Summary { get; set; }
        public string DiagnosticDetail { get; set; }
        public int LatencyMs { get; set; }

        public VpnCheckResult()
        {
            IsConnected = false;
            ReasonCode = "UNKNOWN";
            Summary = string.Empty;
            DiagnosticDetail = string.Empty;
            LatencyMs = -1;
        }
    }

    internal sealed class AdapterInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public OperationalStatus Status { get; set; }

        public override string ToString()
        {
            string state = Status == OperationalStatus.Up ? "Подключён" : "Отключён";
            return string.Format("{0} [{1}] — {2}", Name, state, Description);
        }
    }

    internal sealed class VpnMonitor
    {
        private readonly object _probeLock = new object();
        private DateTime _lastProbeUtc = DateTime.MinValue;
        private bool _probeInFlight = false;
        private bool _lastProbeOk = true;
        private int _lastProbeLatencyMs = -1;
        private int _consecutiveProbeFailures = 0;
        private string _lastProbeDetail = "Проверка канала ещё не выполнялась";

        private const int ProbeIntervalMs = 4000;
        private const int ProbeTimeoutMs = 3500;
        private const int MaxConsecutiveFailures = 3;

        public void ResetProbeState()
        {
            lock (_probeLock)
            {
                _lastProbeUtc = DateTime.MinValue;
                _lastProbeOk = true;
                _lastProbeLatencyMs = -1;
                _consecutiveProbeFailures = 0;
                _lastProbeDetail = "Проверка канала ещё не выполнялась";
            }
        }

        public static List<AdapterInfo> GetNetworkAdapters()
        {
            List<AdapterInfo> list = new List<AdapterInfo>();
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
                    AdapterInfo info = new AdapterInfo();
                    info.Name = nic.Name ?? string.Empty;
                    info.Description = nic.Description ?? string.Empty;
                    info.Status = nic.OperationalStatus;
                    list.Add(info);
                }
            }
            catch
            {
            }

            list.Sort(delegate(AdapterInfo a, AdapterInfo b)
            {
                int upCompare = (b.Status == OperationalStatus.Up).CompareTo(a.Status == OperationalStatus.Up);
                if (upCompare != 0)
                {
                    return upCompare;
                }
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public VpnCheckResult CheckVpn(AppSettings settings)
        {
            if (settings == null)
            {
                VpnCheckResult empty = new VpnCheckResult();
                empty.IsConnected = false;
                empty.ReasonCode = "NO_SETTINGS";
                empty.Summary = "Настройки не загружены";
                empty.DiagnosticDetail = "Объект AppSettings равен null.";
                return empty;
            }

            if (settings.VpnMode == AppSettings.VpnModeCustomProcess)
            {
                return CheckCustomProcess(settings.CustomVpnExePath);
            }

            if (settings.VpnMode == AppSettings.VpnModeNetworkAdapter)
            {
                return CheckCustomAdapter(settings.CustomAdapterName);
            }

            return CheckHappAuto(settings.DeepConnectivityCheck);
        }

        private VpnCheckResult CheckCustomProcess(string targetExePath)
        {
            VpnCheckResult result = new VpnCheckResult();
            if (string.IsNullOrEmpty(targetExePath) || targetExePath.Trim().Length == 0)
            {
                result.IsConnected = false;
                result.ReasonCode = "CUSTOM_PROCESS_EMPTY";
                result.Summary = "Не выбран процесс VPN-клиента";
                result.DiagnosticDetail = "В режиме отслеживания другого VPN-процесса поле пути пустое.";
                return result;
            }

            string trimmed = targetExePath.Trim();
            string targetFileName = Path.GetFileNameWithoutExtension(trimmed);
            bool hasDir = trimmed.IndexOf('\\') >= 0 || trimmed.IndexOf('/') >= 0;

            Process[] procs = Process.GetProcesses();
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        if (hasDir)
                        {
                            string pPath = NativeMethods.TryGetProcessPath(p);
                            if (!string.IsNullOrEmpty(pPath) &&
                                string.Equals(pPath, trimmed, StringComparison.OrdinalIgnoreCase))
                            {
                                result.IsConnected = true;
                                result.ReasonCode = "OK";
                                result.Summary = string.Format("VPN-процесс активен: {0} (PID {1})", Path.GetFileName(trimmed), p.Id);
                                result.DiagnosticDetail = string.Format("Совпадение по полному пути: {0} (PID {1}).", DiagnosticLogger.MaskSensitivePaths(pPath), p.Id);
                                return result;
                            }
                        }
                        else if (string.Equals(p.ProcessName, targetFileName, StringComparison.OrdinalIgnoreCase))
                        {
                            result.IsConnected = true;
                            result.ReasonCode = "OK";
                            result.Summary = string.Format("VPN-процесс активен: {0}.exe (PID {1})", p.ProcessName, p.Id);
                            result.DiagnosticDetail = string.Format("Совпадение по имени процесса: {0}.exe (PID {1}).", p.ProcessName, p.Id);
                            return result;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                DisposeProcesses(procs);
            }

            result.IsConnected = false;
            result.ReasonCode = "CUSTOM_PROCESS_DOWN";
            result.Summary = string.Format("VPN-процесс не запущен: {0}", Path.GetFileName(trimmed));
            result.DiagnosticDetail = string.Format("Среди запущенных процессов не найден {0}.", DiagnosticLogger.MaskSensitivePaths(trimmed));
            return result;
        }

        private VpnCheckResult CheckCustomAdapter(string adapterName)
        {
            VpnCheckResult result = new VpnCheckResult();
            if (string.IsNullOrEmpty(adapterName) || adapterName.Trim().Length == 0)
            {
                result.IsConnected = false;
                result.ReasonCode = "CUSTOM_ADAPTER_EMPTY";
                result.Summary = "Не выбран сетевой VPN-адаптер";
                result.DiagnosticDetail = "В режиме отслеживания сетевого адаптера имя адаптера не задано.";
                return result;
            }

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (string.Equals(nic.Name, adapterName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (nic.OperationalStatus == OperationalStatus.Up)
                        {
                            result.IsConnected = true;
                            result.ReasonCode = "OK";
                            result.Summary = string.Format("Адаптер «{0}» подключён", nic.Name);
                            result.DiagnosticDetail = string.Format("Тип={0}, Описание={1}, Статус=Up.", nic.NetworkInterfaceType, nic.Description);
                            return result;
                        }
                        result.IsConnected = false;
                        result.ReasonCode = "CUSTOM_ADAPTER_DOWN";
                        result.Summary = string.Format("Адаптер «{0}» отключён ({1})", nic.Name, nic.OperationalStatus);
                        result.DiagnosticDetail = string.Format("Найден адаптер «{0}» ({1}), но статус={2}.", nic.Name, nic.Description, nic.OperationalStatus);
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                result.IsConnected = false;
                result.ReasonCode = "CUSTOM_ADAPTER_ERROR";
                result.Summary = string.Format("Ошибка проверки адаптера «{0}»", adapterName);
                result.DiagnosticDetail = ex.Message;
                return result;
            }

            result.IsConnected = false;
            result.ReasonCode = "CUSTOM_ADAPTER_NOT_FOUND";
            result.Summary = string.Format("Адаптер «{0}» не найден", adapterName);
            result.DiagnosticDetail = string.Format("Адаптер с точным именем «{0}» отсутствует в списке интерфейсов Windows.", adapterName);
            return result;
        }

        private VpnCheckResult CheckHappAuto(bool deepCheck)
        {
            VpnCheckResult result = new VpnCheckResult();

            string engineName = FindHappEngineProcess();
            if (string.IsNullOrEmpty(engineName))
            {
                ResetProbeState();
                result.IsConnected = false;
                result.ReasonCode = "HAPP_NO_ENGINE";
                result.Summary = "HAPP отключён (ядро xray / sing-box / tun2proxy не запущено)";
                result.DiagnosticDetail = BuildNoEngineDetail();
                return result;
            }

            string tunAdapter = FindHappTunAdapter();
            int sysProxyPort = 0;
            bool sysProxyActive = IsHappSystemProxyActive(out sysProxyPort);

            if (string.IsNullOrEmpty(tunAdapter) && !sysProxyActive)
            {
                ResetProbeState();
                int cfgHttpPort = ReadHappHttpPort();
                bool httpPortListening = CanConnectLocalPort(cfgHttpPort, 150);
                result.IsConnected = false;
                result.ReasonCode = "HAPP_NO_TRANSPORT";
                result.Summary = string.Format("HAPP не подключён (запущен {0}, но нет TUN-адаптера и системного прокси)", engineName);
                result.DiagnosticDetail = string.Format(
                    "Ядро={0}; Найден TUN=нет; Системный прокси Windows=выкл или недоступен; HappRegistryTun={1}; TCP 127.0.0.1:{2}={3}.",
                    engineName,
                    IsHappRegistryTunEnabled() ? "true" : "false",
                    cfgHttpPort,
                    httpPortListening ? "слушает" : "не отвечает");
                return result;
            }

            string transportText;
            if (!string.IsNullOrEmpty(tunAdapter) && sysProxyActive)
            {
                transportText = string.Format("TUN ({0}) + прокси 127.0.0.1:{1}", tunAdapter, sysProxyPort);
            }
            else if (!string.IsNullOrEmpty(tunAdapter))
            {
                transportText = string.Format("TUN ({0})", tunAdapter);
            }
            else
            {
                transportText = string.Format("прокси 127.0.0.1:{0}", sysProxyPort);
            }

            if (!deepCheck)
            {
                result.IsConnected = true;
                result.ReasonCode = "OK";
                result.Summary = string.Format("HAPP активен • {0} • {1}", engineName, transportText);
                result.DiagnosticDetail = "Глубокая проверка канала выключена; активны ядро и транспорт (" + transportText + ").";
                return result;
            }

            // In pure TUN mode, do NOT route the probe through HAPP's local HTTP proxy port (10809),
            // because HAPP enables auto-generated proxy auth in TUN mode (HTTP 407).
            int probeProxyPort = sysProxyActive ? sysProxyPort : 0;
            bool hasTun = !string.IsNullOrEmpty(tunAdapter);
            TriggerProbeIfNeeded(probeProxyPort, hasTun);

            bool probeOk;
            int latency;
            int failCount;
            string lastDetail;
            lock (_probeLock)
            {
                probeOk = _lastProbeOk;
                latency = _lastProbeLatencyMs;
                failCount = _consecutiveProbeFailures;
                lastDetail = _lastProbeDetail;
            }

            if (!probeOk && failCount >= MaxConsecutiveFailures)
            {
                result.IsConnected = false;
                result.ReasonCode = "HAPP_PROBE_FAILED";
                result.LatencyMs = -1;
                result.Summary = string.Format("Нет ответа через туннель HAPP ({0}, {1} ошибок подряд)", transportText, failCount);
                result.DiagnosticDetail = lastDetail;
                return result;
            }

            result.IsConnected = true;
            result.ReasonCode = "OK";
            result.LatencyMs = latency;
            result.DiagnosticDetail = lastDetail;
            if (latency >= 0)
            {
                result.Summary = string.Format("HAPP активен • {0} • {1} • {2} мс", engineName, transportText, latency);
            }
            else
            {
                result.Summary = string.Format("HAPP активен • {0} • {1} • проверка канала...", engineName, transportText);
            }
            return result;
        }

        private static string BuildNoEngineDetail()
        {
            bool happGuiRunning = false;
            bool happDaemonRunning = false;
            Process[] procs = Process.GetProcesses();
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string pn = procs[i].ProcessName;
                        if (string.Equals(pn, "Happ", StringComparison.OrdinalIgnoreCase)) happGuiRunning = true;
                        else if (string.Equals(pn, "happd", StringComparison.OrdinalIgnoreCase)) happDaemonRunning = true;
                    }
                    catch { }
                    finally { try { procs[i].Dispose(); } catch { } }
                }
            }
            catch { }

            return string.Format(
                "Не найдены процессы ядра (xray.exe / sing-box.exe / tun2proxy-bin.exe). Happ.exe={0}, happd.exe={1}. Если используется другой VPN-клиент, выберите режим «Другая VPN-программа» или «Сетевой VPN-адаптер».",
                happGuiRunning ? "запущен" : "нет",
                happDaemonRunning ? "запущен" : "нет");
        }

        private void TriggerProbeIfNeeded(int httpProxyPort, bool hasTun)
        {
            lock (_probeLock)
            {
                if (_probeInFlight)
                {
                    return;
                }
                if ((DateTime.UtcNow - _lastProbeUtc).TotalMilliseconds < ProbeIntervalMs)
                {
                    return;
                }
                _probeInFlight = true;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                int latency = -1;
                string detail = string.Empty;
                try
                {
                    ok = RunConnectivityProbe(httpProxyPort, hasTun, out latency, out detail);
                }
                catch (Exception ex)
                {
                    ok = false;
                    detail = "Исключение во время проверки канала: " + ex.Message;
                }

                lock (_probeLock)
                {
                    _lastProbeUtc = DateTime.UtcNow;
                    _probeInFlight = false;
                    _lastProbeDetail = detail;
                    if (ok)
                    {
                        _lastProbeOk = true;
                        _lastProbeLatencyMs = latency;
                        _consecutiveProbeFailures = 0;
                    }
                    else
                    {
                        _consecutiveProbeFailures++;
                        if (_consecutiveProbeFailures >= MaxConsecutiveFailures)
                        {
                            _lastProbeOk = false;
                            _lastProbeLatencyMs = -1;
                        }
                    }
                }
            });
        }

        private static bool RunConnectivityProbe(int httpProxyPort, bool hasTun, out int latencyMs, out string detail)
        {
            latencyMs = -1;
            string routeLabel = httpProxyPort > 0
                ? string.Format("Proxy 127.0.0.1:{0}", httpProxyPort)
                : (hasTun ? "Direct/TUN" : "Direct");

            string[] urls = new string[]
            {
                "http://cp.cloudflare.com/generate_204",
                "http://connectivitycheck.gstatic.com/generate_204",
                "http://www.msftconnecttest.com/connecttest.txt"
            };

            List<string> errors = new List<string>();
            for (int i = 0; i < urls.Length; i++)
            {
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(urls[i]);
                    req.Method = "GET";
                    req.Timeout = ProbeTimeoutMs;
                    req.ReadWriteTimeout = ProbeTimeoutMs;
                    req.AllowAutoRedirect = false;
                    req.KeepAlive = false;

                    if (httpProxyPort > 0)
                    {
                        req.Proxy = new WebProxy("127.0.0.1", httpProxyPort);
                    }
                    else
                    {
                        req.Proxy = null;
                    }

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code >= 200 && code < 400)
                        {
                            sw.Stop();
                            latencyMs = (int)sw.ElapsedMilliseconds;
                            detail = string.Format("OK ({0} -> HTTP {1} через {2} за {3} мс)", urls[i], code, routeLabel, latencyMs);
                            return true;
                        }
                        errors.Add(string.Format("{0} -> HTTP {1}", urls[i], code));
                    }
                }
                catch (WebException wex)
                {
                    HttpWebResponse errResp = wex.Response as HttpWebResponse;
                    if (errResp != null)
                    {
                        int code = (int)errResp.StatusCode;
                        errResp.Close();
                        if (code == 407 && httpProxyPort > 0)
                        {
                            sw.Stop();
                            latencyMs = (int)sw.ElapsedMilliseconds;
                            detail = string.Format(
                                "Локальный прокси 127.0.0.1:{0} ответил HTTP 407 (включена авторизация прокси в HAPP, процесс прокси жив, {1} мс)",
                                httpProxyPort,
                                latencyMs);
                            return true;
                        }
                        errors.Add(string.Format("{0} -> HTTP {1}", urls[i], code));
                    }
                    else
                    {
                        errors.Add(string.Format("{0} -> {1}: {2}", urls[i], wex.Status, wex.Message));
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(string.Format("{0} -> {1}", urls[i], ex.Message));
                }
            }

            detail = string.Format("Все проверочные URL недоступны ({0}): {1}", routeLabel, string.Join("; ", errors.ToArray()));
            return false;
        }

        private static string FindHappEngineProcess()
        {
            string[] names = new string[] { "xray", "sing-box", "tun2proxy-bin" };
            string fallbackFound = null;

            Process[] procs = Process.GetProcesses();
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        string pname = p.ProcessName;
                        bool match = false;
                        for (int n = 0; n < names.Length; n++)
                        {
                            if (string.Equals(pname, names[n], StringComparison.OrdinalIgnoreCase))
                            {
                                match = true;
                                break;
                            }
                        }
                        if (!match)
                        {
                            continue;
                        }

                        string path = NativeMethods.TryGetProcessPath(p);
                        if (!string.IsNullOrEmpty(path) &&
                            path.IndexOf("\\Happ\\", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return pname + ".exe";
                        }

                        if (fallbackFound == null)
                        {
                            fallbackFound = pname + ".exe";
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                DisposeProcesses(procs);
            }

            return fallbackFound;
        }

        internal static bool IsHappRegistryTunEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Happ\OrganizationDefaults\Preferences\AdvancedSettings", false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object val = key.GetValue("tun");
                    if (val == null)
                    {
                        return false;
                    }
                    string s = val.ToString().Trim().ToLowerInvariant();
                    return s == "true" || s == "1";
                }
            }
            catch
            {
                return false;
            }
        }

        public static string FindHappTunAdapter()
        {
            bool happTunFlag = IsHappRegistryTunEnabled();
            string fallbackTunnel = null;
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up)
                    {
                        continue;
                    }

                    string name = nic.Name ?? string.Empty;
                    string desc = nic.Description ?? string.Empty;
                    string combined = (name + " " + desc).ToLowerInvariant();

                    if (combined.Contains("tailscale") ||
                        combined.Contains("radvpn") ||
                        combined.Contains("radmin") ||
                        combined.Contains("hamachi") ||
                        combined.Contains("hyper-v") ||
                        combined.Contains("vswitch") ||
                        combined.Contains("teredo") ||
                        combined.Contains("ip-https") ||
                        combined.Contains("6to4") ||
                        combined.Contains("wan miniport") ||
                        combined.Contains("wi-fi direct") ||
                        combined.Contains("kernel debug") ||
                        combined.Contains("vmware") ||
                        combined.Contains("virtualbox"))
                    {
                        continue;
                    }

                    if (combined.Contains("happ") ||
                        combined.Contains("sing-box") ||
                        combined.Contains("singbox") ||
                        combined.Contains("tun2proxy") ||
                        combined.Contains("wintun") ||
                        combined.Contains("xray"))
                    {
                        return name;
                    }

                    if (happTunFlag && fallbackTunnel == null &&
                        (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                         combined.Contains("wireguard") ||
                         combined.Contains("tun")))
                    {
                        fallbackTunnel = name;
                    }
                }
            }
            catch
            {
            }

            return fallbackTunnel;
        }

        private static bool IsHappSystemProxyActive(out int port)
        {
            port = 0;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
                {
                    if (key == null)
                    {
                        return false;
                    }

                    object enableObj = key.GetValue("ProxyEnable");
                    if (enableObj == null || Convert.ToInt32(enableObj) != 1)
                    {
                        return false;
                    }

                    object serverObj = key.GetValue("ProxyServer");
                    string server = serverObj != null ? serverObj.ToString().Trim() : string.Empty;
                    if (string.IsNullOrEmpty(server))
                    {
                        return false;
                    }

                    int parsedPort = ParseLocalProxyPort(server);
                    if (parsedPort <= 0)
                    {
                        parsedPort = ReadHappHttpPort();
                    }

                    if (parsedPort > 0 && CanConnectLocalPort(parsedPort, 300))
                    {
                        port = parsedPort;
                        return true;
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static int ParseLocalProxyPort(string proxyServer)
        {
            if (string.IsNullOrEmpty(proxyServer))
            {
                return 0;
            }

            string[] parts = proxyServer.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                int eqIdx = part.IndexOf('=');
                if (eqIdx >= 0)
                {
                    string scheme = part.Substring(0, eqIdx).Trim().ToLowerInvariant();
                    if (scheme != "http" && scheme != "https" && scheme != "socks")
                    {
                        continue;
                    }
                    part = part.Substring(eqIdx + 1).Trim();
                }

                int colonIdx = part.LastIndexOf(':');
                if (colonIdx > 0 && colonIdx + 1 < part.Length)
                {
                    string host = part.Substring(0, colonIdx).Trim();
                    string portStr = part.Substring(colonIdx + 1).Trim();
                    int p;
                    if ((host == "127.0.0.1" || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) &&
                        int.TryParse(portStr, out p) && p > 0 && p <= 65535)
                    {
                        return p;
                    }
                }
            }

            return 0;
        }

        internal static int ReadHappHttpPort()
        {
            return ReadHappPort("HTTPPort", 10809);
        }

        internal static int ReadHappSocksPort()
        {
            return ReadHappPort("Socks5Port", 10808);
        }

        private static int ReadHappPort(string valueName, int defaultPort)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Happ\OrganizationDefaults\Preferences\allowConnectionFromLAN", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(valueName);
                        int port;
                        if (val != null && int.TryParse(val.ToString(), out port) && port > 0 && port <= 65535)
                        {
                            return port;
                        }
                    }
                }
            }
            catch
            {
            }
            return defaultPort;
        }

        internal static bool CanConnectLocalPort(int port, int timeoutMs)
        {
            if (port <= 0 || port > 65535)
            {
                return false;
            }

            try
            {
                using (TcpClient client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect("127.0.0.1", port, null, null);
                    bool signaled = ar.AsyncWaitHandle.WaitOne(timeoutMs, false);
                    if (!signaled)
                    {
                        return false;
                    }
                    client.EndConnect(ar);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void DisposeProcesses(Process[] procs)
        {
            if (procs == null)
            {
                return;
            }
            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    procs[i].Dispose();
                }
                catch
                {
                }
            }
        }
    }
}
