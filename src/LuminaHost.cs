using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LuminaEmby
{
    static class Program
    {
        private static HttpListener _listener;
        private static string _webRoot;
        private static string _configPath;
        private static string _profileDir;
        private static volatile bool _running = true;
        private static long _lastHeartbeatTicks = DateTime.UtcNow.Ticks;
        private static volatile bool _clientConnected = false;
        private static long _shutdownRequestedTicks = 0;

        private static readonly string[] VideoExts = { "mp4", "mkv", "webm", "mov", "m4v", "avi", "ts", "flv", "wmv" };
        private static readonly string[] SubExts = { "srt", "ass", "ssa", "vtt", "lrc", "sub" };

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Enable TLS 1.2 (3072) and TLS 1.3 (12288 if available) and allow private LAN self-signed certs
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls;
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            }
            catch { }
            ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
            ServicePointManager.DefaultConnectionLimit = 32;

            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            _webRoot = Path.Combine(appDir, "web");
            bool isPortable = File.Exists(Path.Combine(appDir, "portable.flag"));

            if (isPortable)
            {
                string portableDataDir = Path.Combine(appDir, "data");
                Directory.CreateDirectory(portableDataDir);
                _configPath = Path.Combine(portableDataDir, "lumina-config.json");
                _profileDir = Path.Combine(portableDataDir, "EdgeAppProfile");
                Directory.CreateDirectory(_profileDir);
            }
            else
            {
                string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuminaEmby");
                Directory.CreateDirectory(dataDir);
                _configPath = Path.Combine(dataDir, "lumina-config.json");

                string localDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuminaEmby");
                _profileDir = Path.Combine(localDataDir, "EdgeAppProfile");
                Directory.CreateDirectory(_profileDir);
            }

            if (!Directory.Exists(_webRoot))
            {
                MessageBox.Show("找不到界面资源目录 (web)，请重新运行安装程序。", "Lumina Emby", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            int port = GetFreePort();
            string baseUrl = string.Format("http://127.0.0.1:{0}/", port);

            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add(baseUrl);
                _listener.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动本地服务失败：" + ex.Message, "Lumina Emby", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Start HTTP request loop in background
            ThreadPool.QueueUserWorkItem(delegate { ListenLoop(); });

            // Launch native standalone desktop window using built-in Microsoft Edge (or Chrome fallback)
            Process browserProc = LaunchAppWindow(baseUrl);
            if (browserProc == null)
            {
                try { Process.Start(baseUrl); } catch { }
            }

            // Lifecycle watchdog: stay alive while UI is active, exit cleanly after window closes
            DateTime startupTime = DateTime.UtcNow;
            while (_running)
            {
                Thread.Sleep(400);
                long nowTicks = DateTime.UtcNow.Ticks;

                long sdTicks = Interlocked.Read(ref _shutdownRequestedTicks);
                if (sdTicks > 0)
                {
                    double sinceShutdown = TimeSpan.FromTicks(nowTicks - sdTicks).TotalSeconds;
                    long hbTicks = Interlocked.Read(ref _lastHeartbeatTicks);
                    if (hbTicks > sdTicks)
                    {
                        // Page reloaded (F5) -> cancel shutdown
                        Interlocked.Exchange(ref _shutdownRequestedTicks, 0);
                    }
                    else if (sinceShutdown > 1.8)
                    {
                        _running = false;
                        break;
                    }
                }

                if (_clientConnected)
                {
                    double idleSec = TimeSpan.FromTicks(nowTicks - Interlocked.Read(ref _lastHeartbeatTicks)).TotalSeconds;
                    if (idleSec > 12.0)
                    {
                        _running = false;
                        break;
                    }
                }
                else
                {
                    if ((DateTime.UtcNow - startupTime).TotalSeconds > 30.0)
                    {
                        _running = false;
                        break;
                    }
                }
            }

            try { _listener.Stop(); _listener.Close(); } catch { }
        }

        private static int GetFreePort()
        {
            TcpListener tl = new TcpListener(IPAddress.Loopback, 0);
            tl.Start();
            int port = ((IPEndPoint)tl.LocalEndpoint).Port;
            tl.Stop();
            return port;
        }

        private static string FindChromiumBrowser()
        {
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string[] candidates = new string[]
            {
                Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(local, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(local, @"Google\Chrome\Application\chrome.exe")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!string.IsNullOrEmpty(candidates[i]) && File.Exists(candidates[i]))
                {
                    return candidates[i];
                }
            }
            return null;
        }

        private static Process LaunchAppWindow(string url)
        {
            string exe = FindChromiumBrowser();
            if (exe == null) return null;

            string arguments = string.Format(
                "--app=\"{0}\" --user-data-dir=\"{1}\" --window-size=1360,860 --no-first-run --no-default-browser-check --disable-features=TranslateUI",
                url,
                _profileDir
            );

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = arguments;
                psi.UseShellExecute = false;
                return Process.Start(psi);
            }
            catch
            {
                return null;
            }
        }

        private static void ListenLoop()
        {
            while (_running && _listener != null && _listener.IsListening)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(delegate { HandleContext(ctx); });
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private static void HandleContext(HttpListenerContext ctx)
        {
            HttpListenerRequest req = ctx.Request;
            HttpListenerResponse res = ctx.Response;

            try
            {
                string path = req.Url.AbsolutePath;

                if (path == "/api/heartbeat")
                {
                    _clientConnected = true;
                    Interlocked.Exchange(ref _lastHeartbeatTicks, DateTime.UtcNow.Ticks);
                    WriteJson(res, 200, "{\"ok\":true}");
                    return;
                }

                if (path == "/api/shutdown")
                {
                    Interlocked.Exchange(ref _shutdownRequestedTicks, DateTime.UtcNow.Ticks);
                    WriteJson(res, 200, "{\"ok\":true}");
                    return;
                }

                if (path == "/api/system-theme")
                {
                    string theme = GetWindowsTheme();
                    WriteJson(res, 200, string.Format("{{\"theme\":\"{0}\"}}", theme));
                    return;
                }

                if (path == "/api/config")
                {
                    if (req.HttpMethod == "GET")
                    {
                        if (File.Exists(_configPath))
                        {
                            string raw = File.ReadAllText(_configPath, Encoding.UTF8);
                            WriteJson(res, 200, raw);
                        }
                        else
                        {
                            WriteJson(res, 200, "{}");
                        }
                    }
                    else if (req.HttpMethod == "POST")
                    {
                        string body = ReadBodyText(req);
                        File.WriteAllText(_configPath, body, Encoding.UTF8);
                        WriteJson(res, 200, "{\"ok\":true}");
                    }
                    return;
                }

                if (path == "/api/emby-proxy")
                {
                    HandleEmbyProxy(req, res);
                    return;
                }

                if (path == "/api/dialog/open-video")
                {
                    HandleOpenVideoDialog(res);
                    return;
                }

                if (path == "/api/dialog/open-subtitle")
                {
                    HandleOpenSubtitleDialog(res);
                    return;
                }

                if (path == "/api/dialog/select-external-player")
                {
                    HandleSelectExternalPlayer(res);
                    return;
                }

                if (path == "/api/dialog/save-screenshot")
                {
                    HandleSaveScreenshot(req, res);
                    return;
                }

                if (path == "/api/dialog/save-text")
                {
                    HandleSaveTextFile(req, res);
                    return;
                }

                if (path == "/api/read-file")
                {
                    HandleReadFile(req, res);
                    return;
                }

                if (path == "/api/companion-subtitles")
                {
                    HandleCompanionSubtitles(req, res);
                    return;
                }

                if (path == "/api/local-stream")
                {
                    HandleLocalStream(req, res);
                    return;
                }

                if (path == "/api/launch-external")
                {
                    HandleLaunchExternal(req, res);
                    return;
                }

                ServeStaticFile(path, res);
            }
            catch (Exception ex)
            {
                try
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> errObj = new Dictionary<string, object>();
                    errObj["ok"] = false;
                    errObj["error"] = ex.Message;
                    WriteJson(res, 500, js.Serialize(errObj));
                }
                catch { }
            }
        }

        private static string GetWindowsTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val != null && Convert.ToInt32(val) == 1)
                        {
                            return "light";
                        }
                    }
                }
            }
            catch { }
            return "dark";
        }

        private static string ReadBodyText(HttpListenerRequest req)
        {
            using (StreamReader sr = new StreamReader(req.InputStream, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static void WriteJson(HttpListenerResponse res, int statusCode, string json)
        {
            byte[] buf = Encoding.UTF8.GetBytes(json);
            res.StatusCode = statusCode;
            res.ContentType = "application/json; charset=utf-8";
            res.Headers["Cache-Control"] = "no-store";
            res.ContentLength64 = buf.Length;
            using (Stream os = res.OutputStream)
            {
                os.Write(buf, 0, buf.Length);
            }
        }

        private static void HandleEmbyProxy(HttpListenerRequest req, HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 50 * 1024 * 1024;
            string rawBody = ReadBodyText(req);
            Dictionary<string, object> payload = js.Deserialize<Dictionary<string, object>>(rawBody);

            string targetUrl = payload.ContainsKey("url") && payload["url"] != null ? payload["url"].ToString() : "";
            string method = payload.ContainsKey("method") && payload["method"] != null ? payload["method"].ToString() : "GET";
            string responseType = payload.ContainsKey("responseType") && payload["responseType"] != null ? payload["responseType"].ToString() : "json";

            Dictionary<string, object> result = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(targetUrl))
            {
                result["ok"] = false;
                result["error"] = "缺少请求地址";
                WriteJson(res, 200, js.Serialize(result));
                return;
            }

            try
            {
                HttpWebRequest webReq = (HttpWebRequest)WebRequest.Create(targetUrl);
                webReq.Method = method;
                webReq.Timeout = 15000;
                webReq.ReadWriteTimeout = 15000;

                if (payload.ContainsKey("headers") && payload["headers"] is Dictionary<string, object>)
                {
                    Dictionary<string, object> hdrs = (Dictionary<string, object>)payload["headers"];
                    foreach (KeyValuePair<string, object> kv in hdrs)
                    {
                        if (kv.Value == null) continue;
                        string k = kv.Key.ToLowerInvariant();
                        string v = kv.Value.ToString();
                        if (k == "accept") webReq.Accept = v;
                        else if (k == "content-type") webReq.ContentType = v;
                        else if (k == "user-agent") webReq.UserAgent = v;
                        else if (k == "host" || k == "connection" || k == "content-length" || k == "referer") continue;
                        else webReq.Headers[kv.Key] = v;
                    }
                }

                if (payload.ContainsKey("body") && payload["body"] != null && method != "GET" && method != "HEAD")
                {
                    string bodyStr = payload["body"] is string ? (string)payload["body"] : js.Serialize(payload["body"]);
                    byte[] bodyBytes = Encoding.UTF8.GetBytes(bodyStr);
                    if (string.IsNullOrEmpty(webReq.ContentType)) webReq.ContentType = "application/json";
                    webReq.ContentLength = bodyBytes.Length;
                    using (Stream reqStream = webReq.GetRequestStream())
                    {
                        reqStream.Write(bodyBytes, 0, bodyBytes.Length);
                    }
                }

                using (HttpWebResponse webRes = (HttpWebResponse)webReq.GetResponse())
                {
                    int code = (int)webRes.StatusCode;
                    result["ok"] = true;
                    result["status"] = code;

                    if (code == 204)
                    {
                        result["data"] = null;
                    }
                    else if (responseType == "text")
                    {
                        using (StreamReader sr = new StreamReader(webRes.GetResponseStream(), Encoding.UTF8))
                        {
                            result["data"] = sr.ReadToEnd();
                        }
                    }
                    else
                    {
                        using (StreamReader sr = new StreamReader(webRes.GetResponseStream(), Encoding.UTF8))
                        {
                            string text = sr.ReadToEnd();
                            try { result["data"] = js.DeserializeObject(text); }
                            catch { result["data"] = text; }
                        }
                    }
                }
            }
            catch (WebException wex)
            {
                result["ok"] = false;
                if (wex.Response is HttpWebResponse)
                {
                    HttpWebResponse errRes = (HttpWebResponse)wex.Response;
                    result["status"] = (int)errRes.StatusCode;
                    string errText = "";
                    try
                    {
                        using (StreamReader sr = new StreamReader(errRes.GetResponseStream(), Encoding.UTF8))
                        {
                            errText = sr.ReadToEnd();
                        }
                    }
                    catch { }
                    result["error"] = string.IsNullOrEmpty(errText) ? ("HTTP " + (int)errRes.StatusCode) : errText;
                }
                else
                {
                    result["status"] = 0;
                    result["error"] = "无法连接到 Emby 服务器：" + wex.Message;
                }
            }
            catch (Exception ex)
            {
                result["ok"] = false;
                result["status"] = 0;
                result["error"] = ex.Message;
            }

            WriteJson(res, 200, js.Serialize(result));
        }

        private static T RunOnStaThread<T>(Func<T> action)
        {
            T result = default(T);
            Exception captured = null;
            Thread t = new Thread(delegate ()
            {
                try { result = action(); }
                catch (Exception ex) { captured = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (captured != null) throw captured;
            return result;
        }

        private static Form CreateTopMostOwner()
        {
            Form f = new Form();
            f.TopMost = true;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-2000, -2000);
            f.Size = new Size(1, 1);
            f.ShowInTaskbar = false;
            return f;
        }

        private static void HandleOpenVideoDialog(HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> chosen = RunOnStaThread<Dictionary<string, object>>(delegate ()
            {
                using (Form owner = CreateTopMostOwner())
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择本地视频文件";
                    dlg.Filter = "视频文件|*.mp4;*.mkv;*.webm;*.mov;*.m4v;*.avi;*.ts;*.flv;*.wmv|所有文件|*.*";
                    dlg.Multiselect = false;
                    if (dlg.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrEmpty(dlg.FileName))
                    {
                        Dictionary<string, object> d = new Dictionary<string, object>();
                        d["path"] = dlg.FileName;
                        d["name"] = Path.GetFileName(dlg.FileName);
                        d["dir"] = Path.GetDirectoryName(dlg.FileName);
                        return d;
                    }
                }
                return null;
            });
            WriteJson(res, 200, chosen != null ? js.Serialize(chosen) : "null");
        }

        private static void HandleOpenSubtitleDialog(HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            List<Dictionary<string, object>> list = RunOnStaThread<List<Dictionary<string, object>>>(delegate ()
            {
                List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
                using (Form owner = CreateTopMostOwner())
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择外挂字幕文件（可多选）";
                    dlg.Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt;*.lrc;*.sub|所有文件|*.*";
                    dlg.Multiselect = true;
                    if (dlg.ShowDialog(owner) == DialogResult.OK)
                    {
                        foreach (string fp in dlg.FileNames)
                        {
                            Dictionary<string, object> d = new Dictionary<string, object>();
                            d["path"] = fp;
                            d["name"] = Path.GetFileName(fp);
                            d["ext"] = Path.GetExtension(fp).TrimStart('.').ToLowerInvariant();
                            items.Add(d);
                        }
                    }
                }
                return items;
            });
            WriteJson(res, 200, js.Serialize(list));
        }

        private static void HandleSelectExternalPlayer(HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            string fp = RunOnStaThread<string>(delegate ()
            {
                using (Form owner = CreateTopMostOwner())
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择外部播放器（如 mpv.exe / PotPlayerMini64.exe）";
                    dlg.Filter = "可执行程序 (*.exe)|*.exe";
                    if (dlg.ShowDialog(owner) == DialogResult.OK)
                    {
                        return dlg.FileName;
                    }
                }
                return null;
            });
            Dictionary<string, object> outObj = new Dictionary<string, object>();
            outObj["path"] = fp;
            WriteJson(res, 200, js.Serialize(outObj));
        }

        private static void HandleSaveScreenshot(HttpListenerRequest req, HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 64 * 1024 * 1024;
            Dictionary<string, object> payload = js.Deserialize<Dictionary<string, object>>(ReadBodyText(req));
            string dataUrl = payload.ContainsKey("dataUrl") ? payload["dataUrl"].ToString() : "";
            string defaultName = payload.ContainsKey("defaultName") ? payload["defaultName"].ToString() : "Lumina_Screenshot.png";

            Dictionary<string, object> outObj = RunOnStaThread<Dictionary<string, object>>(delegate ()
            {
                Dictionary<string, object> r = new Dictionary<string, object>();
                using (Form owner = CreateTopMostOwner())
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Title = "保存带字幕高清截图";
                    dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    dlg.FileName = defaultName;
                    dlg.Filter = "PNG 图像 (*.png)|*.png";
                    if (dlg.ShowDialog(owner) == DialogResult.OK)
                    {
                        string prefix = "base64,";
                        int idx = dataUrl.IndexOf(prefix);
                        string b64 = idx >= 0 ? dataUrl.Substring(idx + prefix.Length) : dataUrl;
                        File.WriteAllBytes(dlg.FileName, Convert.FromBase64String(b64));
                        r["ok"] = true;
                        r["filePath"] = dlg.FileName;
                    }
                    else
                    {
                        r["ok"] = false;
                        r["canceled"] = true;
                    }
                }
                return r;
            });
            WriteJson(res, 200, js.Serialize(outObj));
        }

        private static void HandleSaveTextFile(HttpListenerRequest req, HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 32 * 1024 * 1024;
            Dictionary<string, object> payload = js.Deserialize<Dictionary<string, object>>(ReadBodyText(req));
            string content = payload.ContainsKey("content") ? payload["content"].ToString() : "";
            string defaultName = payload.ContainsKey("defaultName") ? payload["defaultName"].ToString() : "subtitles.srt";

            Dictionary<string, object> outObj = RunOnStaThread<Dictionary<string, object>>(delegate ()
            {
                Dictionary<string, object> r = new Dictionary<string, object>();
                using (Form owner = CreateTopMostOwner())
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Title = "导出双语字幕文件";
                    dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                    dlg.FileName = defaultName;
                    dlg.Filter = "SRT 字幕文件 (*.srt)|*.srt|所有文件|*.*";
                    if (dlg.ShowDialog(owner) == DialogResult.OK)
                    {
                        File.WriteAllText(dlg.FileName, content, new UTF8Encoding(false));
                        r["ok"] = true;
                        r["filePath"] = dlg.FileName;
                    }
                    else
                    {
                        r["ok"] = false;
                        r["canceled"] = true;
                    }
                }
                return r;
            });
            WriteJson(res, 200, js.Serialize(outObj));
        }

        private static void HandleReadFile(HttpListenerRequest req, HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> payload = js.Deserialize<Dictionary<string, object>>(ReadBodyText(req));
            string filePath = payload.ContainsKey("filePath") ? payload["filePath"].ToString() : "";

            Dictionary<string, object> r = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                r["ok"] = false;
                r["error"] = "文件不存在";
                WriteJson(res, 200, js.Serialize(r));
                return;
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            r["ok"] = true;
            r["name"] = Path.GetFileName(filePath);
            r["base64"] = Convert.ToBase64String(bytes);
            WriteJson(res, 200, js.Serialize(r));
        }

        private static void HandleCompanionSubtitles(HttpListenerRequest req, HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> payload = js.Deserialize<Dictionary<string, object>>(ReadBodyText(req));
            string videoPath = payload.ContainsKey("videoPath") ? payload["videoPath"].ToString() : "";

            List<Dictionary<string, object>> matches = new List<Dictionary<string, object>>();
            try
            {
                string dir = Path.GetDirectoryName(videoPath);
                string baseName = Path.GetFileNameWithoutExtension(videoPath).ToLowerInvariant();
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    foreach (string fp in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(fp).TrimStart('.').ToLowerInvariant();
                        bool isSub = false;
                        for (int i = 0; i < SubExts.Length; i++) { if (SubExts[i] == ext) { isSub = true; break; } }
                        if (!isSub) continue;

                        string fileName = Path.GetFileName(fp);
                        if (fileName.ToLowerInvariant().StartsWith(baseName))
                        {
                            Dictionary<string, object> item = new Dictionary<string, object>();
                            item["path"] = fp;
                            item["name"] = fileName;
                            item["ext"] = ext;
                            matches.Add(item);
                        }
                    }
                }
            }
            catch { }

            WriteJson(res, 200, js.Serialize(matches));
        }

        private static void HandleLocalStream(HttpListenerRequest req, HttpListenerResponse res)
        {
            string filePath = req.QueryString["path"];
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                res.StatusCode = 404;
                res.Close();
                return;
            }

            FileInfo fi = new FileInfo(filePath);
            long totalLen = fi.Length;
            string ext = fi.Extension.ToLowerInvariant();
            string contentType = "video/mp4";
            if (ext == ".mkv") contentType = "video/x-matroska";
            else if (ext == ".webm") contentType = "video/webm";
            else if (ext == ".mov") contentType = "video/quicktime";
            else if (ext == ".avi") contentType = "video/x-msvideo";
            else if (ext == ".ts") contentType = "video/mp2t";

            long start = 0;
            long end = totalLen - 1;
            bool isPartial = false;

            string rangeHeader = req.Headers["Range"];
            if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes="))
            {
                isPartial = true;
                string rangeSpec = rangeHeader.Substring(6).Split(',')[0].Trim();
                string[] parts = rangeSpec.Split('-');
                if (parts.Length == 2)
                {
                    if (!string.IsNullOrEmpty(parts[0])) long.TryParse(parts[0], out start);
                    if (!string.IsNullOrEmpty(parts[1])) long.TryParse(parts[1], out end);
                }
                if (end >= totalLen) end = totalLen - 1;
                if (start < 0 || start > end)
                {
                    res.StatusCode = 416;
                    res.Headers["Content-Range"] = string.Format("bytes */{0}", totalLen);
                    res.Close();
                    return;
                }
            }

            long chunkLength = end - start + 1;
            res.ContentType = contentType;
            res.Headers["Accept-Ranges"] = "bytes";
            if (isPartial)
            {
                res.StatusCode = 206;
                res.Headers["Content-Range"] = string.Format("bytes {0}-{1}/{2}", start, end, totalLen);
            }
            else
            {
                res.StatusCode = 200;
            }
            res.ContentLength64 = chunkLength;

            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    fs.Seek(start, SeekOrigin.Begin);
                    byte[] buffer = new byte[65536];
                    long remaining = chunkLength;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int read = fs.Read(buffer, 0, toRead);
                        if (read <= 0) break;
                        res.OutputStream.Write(buffer, 0, read);
                        remaining -= read;
                    }
                }
            }
            catch
            {
                // Client aborted range request during video seeking — normal behavior
            }
            finally
            {
                try { res.OutputStream.Close(); } catch { }
            }
        }

        private static void HandleLaunchExternal(HttpListenerRequest req, HttpListenerResponse res)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> payload = js.Deserialize<Dictionary<string, object>>(ReadBodyText(req));
            string playerPath = payload.ContainsKey("playerPath") ? payload["playerPath"].ToString() : "";
            string mediaUrl = payload.ContainsKey("mediaUrl") ? payload["mediaUrl"].ToString() : "";

            Dictionary<string, object> r = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(playerPath) || !File.Exists(playerPath))
            {
                r["ok"] = false;
                r["error"] = "未配置或找不到外部播放器路径";
                WriteJson(res, 200, js.Serialize(r));
                return;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = playerPath;
                psi.Arguments = string.Format("\"{0}\"", mediaUrl);
                psi.UseShellExecute = true;
                Process.Start(psi);
                r["ok"] = true;
            }
            catch (Exception ex)
            {
                r["ok"] = false;
                r["error"] = ex.Message;
            }
            WriteJson(res, 200, js.Serialize(r));
        }

        private static void ServeStaticFile(string urlPath, HttpListenerResponse res)
        {
            if (string.IsNullOrEmpty(urlPath) || urlPath == "/") urlPath = "/index.html";
            string rel = urlPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.GetFullPath(Path.Combine(_webRoot, rel));

            if (!fullPath.StartsWith(Path.GetFullPath(_webRoot), StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            {
                res.StatusCode = 404;
                res.Close();
                return;
            }

            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            string mime = "application/octet-stream";
            if (ext == ".html") mime = "text/html; charset=utf-8";
            else if (ext == ".css") mime = "text/css; charset=utf-8";
            else if (ext == ".js") mime = "application/javascript; charset=utf-8";
            else if (ext == ".png") mime = "image/png";
            else if (ext == ".ico") mime = "image/x-icon";
            else if (ext == ".svg") mime = "image/svg+xml";
            else if (ext == ".json") mime = "application/json; charset=utf-8";

            byte[] data = File.ReadAllBytes(fullPath);
            res.StatusCode = 200;
            res.ContentType = mime;
            res.ContentLength64 = data.Length;
            using (Stream os = res.OutputStream)
            {
                os.Write(data, 0, data.Length);
            }
        }
    }
}
