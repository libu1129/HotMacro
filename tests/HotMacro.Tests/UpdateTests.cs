using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HotMacro.Model;
using HotMacro.Services;

namespace HotMacro.Tests
{
    /// <summary>새 버전 확인·받기·바꿔 끼우기. 인터넷 대신 127.0.0.1의 가짜 GitHub 서버를 쓴다.</summary>
    internal static class UpdateTests
    {
        public static void RunAll()
        {
            Console.WriteLine("[업데이트]");
            T.Run("판 번호 읽기·비교·하루 한 번", VersionRules);
            T.Run("릴리스 응답에서 받을 파일 고르기(이름·주소·크기·지문)", ParseRelease);
            T.Run("설정 값 왕복(확인 여부·마지막 확인 시각)", SettingsValues);
            T.Run("가짜 서버: 넘겨주기 따라 받고 지문 확인, 틀리면 받은 파일을 남기지 않음", DownloadCases);
            T.Run("가짜 서버: 접속 오류·한도·시간 초과는 알아들을 말로", ErrorMessages);
            T.Run("받은 exe 안의 이름·버전 확인", AssemblyChecks);
            T.Run("실행 중인 exe 바꿔 끼우기·되돌리기·남은 파일 치우기", SwapCases);
            T.Run("다시 시작 인자: 같은 폴더의 '이름.old…'만 받아들임", UpdatedArgRules);
            T.Run("새 버전으로 다시 시작: 앞 실행이 끝나면 뜨고 넘겨받은 전 버전 파일만 치움(실제 앱 두 벌)", RestartHandoff);
        }

        // ---------------- 규칙 ----------------

        private static void VersionRules()
        {
            T.Eq(new Version(1, 0, 2), UpdateService.ParseTagVersion("v1.0.2"), "v 붙은 꼬리표");
            T.Eq(new Version(1, 0, 2), UpdateService.ParseTagVersion("1.0.2"), "v 없는 꼬리표");
            T.Eq(new Version(1, 1, 0), UpdateService.ParseTagVersion("V1.1"), "두 마디는 빌드 0");
            T.Eq(new Version(1, 0, 2), UpdateService.ParseTagVersion("v1.0.2.7"), "네째 마디는 버림");
            T.Eq(null, UpdateService.ParseTagVersion("v1.1.0-rc1"), "미리 보기 꼬리는 거절");
            T.Eq(null, UpdateService.ParseTagVersion("release"), "숫자 아님");
            T.Eq(null, UpdateService.ParseTagVersion(""), "빈 글");
            T.Eq(null, UpdateService.ParseTagVersion("v"), "v만");
            T.True(UpdateService.IsNewer(new Version(1, 0, 10), new Version(1, 0, 9)), "1.0.10 > 1.0.9(글자 비교가 아님)");
            T.True(UpdateService.IsNewer(new Version(1, 1, 0), new Version(1, 0, 99)), "부 판이 오르면 새것");
            T.True(!UpdateService.IsNewer(new Version(1, 0, 2), new Version(1, 0, 2)), "같으면 새것 아님");
            T.True(!UpdateService.IsNewer(new Version(1, 0, 1), new Version(1, 0, 2)), "낮으면 새것 아님(내려가지 않음)");
            T.True(!UpdateService.IsNewer(new Version(1, 0, 2, 9), new Version(1, 0, 2, 0)), "네째 마디만 다르면 같은 판");
            T.True(!UpdateService.IsNewer(null, new Version(1, 0, 2)), "못 읽은 판은 새것 아님");

            var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            T.True(UpdateService.IsDue(null, now), "한 번도 안 했으면 확인");
            T.True(!UpdateService.IsDue(now.AddHours(-23), now), "23시간 전이면 아직");
            T.True(UpdateService.IsDue(now.AddHours(-24), now), "24시간 지나면 확인");
            T.True(UpdateService.IsDue(now.AddDays(2), now), "시계가 뒤로 가 마지막 확인이 앞날이면 확인");
            T.True(!UpdateService.IsDue(now.AddMinutes(2), now), "몇 분 앞은 시계 차이로 보고 기다림");

            T.Eq("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
                UpdateService.ParseDigest("sha256:ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789"), "지문은 소문자로");
            T.Eq(null, UpdateService.ParseDigest("sha512:abcd"), "다른 방식");
            T.Eq(null, UpdateService.ParseDigest("sha256:xyz"), "16진수 아님");
            T.Eq(null, UpdateService.ParseDigest("sha256:" + new string('a', 63)), "길이 틀림");
            T.Eq(null, UpdateService.ParseDigest(null), "없음");

            string ua = UpdateService.UserAgent;
            T.True(ua.StartsWith("HotMacro/" + UpdateService.Short(UpdateService.CurrentVersion), StringComparison.Ordinal), "User-Agent는 앱 이름·판: " + ua);
            T.True(ua.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 && ua.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0,
                "User-Agent에 사용자·PC 이름이 없음");
        }

        private const string Prefix = "https://github.com/libu1129/HotMacro/releases/download/";

        internal static string ReleaseJson(string tag, string assetName = "HotMacro.exe", string url = null, object size = null, string digest = "default",
            bool prerelease = false, bool draft = false, bool withAssets = true)
        {
            url = url ?? Prefix + tag + "/" + assetName;
            if (digest == "default") digest = "sha256:" + new string('0', 64);
            var asset = new Dictionary<string, object>
            {
                ["name"] = assetName,
                ["size"] = size ?? 300544,
                ["browser_download_url"] = url,
                ["digest"] = digest,
                ["uploader"] = new Dictionary<string, object> { ["login"] = "someone" },
            };
            var root = new Dictionary<string, object>
            {
                ["tag_name"] = tag,
                ["name"] = "HotMacro " + tag,
                ["draft"] = draft,
                ["prerelease"] = prerelease,
                ["body"] = "고친 것\n- 줄바꿈과 \"따옴표\" 😀",
            };
            if (withAssets)
                root["assets"] = new List<object> { new Dictionary<string, object> { ["name"] = "HotMacro.zip", ["size"] = 5 }, asset };
            return Json.Write(root);
        }

        private static void ParseRelease()
        {
            var svc = UpdateService.GitHub;
            var ok = svc.ParseLatest(ReleaseJson("v1.0.3"));
            T.True(ok != null && ok.CanInstall, "제대로 된 릴리스는 받을 수 있음");
            T.Eq(new Version(1, 0, 3), ok.Version, "판");
            T.Eq(300544L, ok.Size, "크기");
            T.Eq(Prefix + "v1.0.3/HotMacro.exe", ok.AssetUrl, "주소");

            T.True(svc.ParseLatest(ReleaseJson("v1.0.3", prerelease: true)) == null, "미리 보기는 안 봄");
            T.True(svc.ParseLatest(ReleaseJson("v1.0.3", draft: true)) == null, "초안은 안 봄");
            T.True(svc.ParseLatest(ReleaseJson("v1.0.3-beta")) == null, "꼬리 붙은 판");

            var foreign = svc.ParseLatest(ReleaseJson("v1.0.3", url: "https://github.com/someone/HotMacro/releases/download/v1.0.3/HotMacro.exe"));
            T.True(foreign != null && !foreign.CanInstall && foreign.Version == new Version(1, 0, 3), "다른 저장소 주소면 판만 알리고 받지 않음");
            var http = svc.ParseLatest(ReleaseJson("v1.0.3", url: "http://github.com/libu1129/HotMacro/releases/download/v1.0.3/HotMacro.exe"));
            T.True(!http.CanInstall, "https가 아니면 받지 않음");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", digest: null)).CanInstall, "지문이 없으면 받지 않음");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", digest: "sha1:abcd")).CanInstall, "sha256이 아니면 받지 않음");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", assetName: "HotMacro-setup.exe")).CanInstall, "이름이 다른 파일만 있으면 받지 않음");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", size: 0)).CanInstall, "크기 0");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", size: 60.0 * 1024 * 1024)).CanInstall, "너무 큼");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", size: "300544")).CanInstall, "크기가 숫자가 아님");
            T.True(!svc.ParseLatest(ReleaseJson("v1.0.3", withAssets: false)).CanInstall, "첨부 없음");

            T.Throws<UpdateException>(() => svc.ParseLatest("<html>rate limited</html>"), "JSON이 아님");
            T.Throws<UpdateException>(() => svc.ParseLatest("[1,2]"), "객체가 아님");
            T.True(svc.ParseLatest("{\"message\":\"Not Found\"}") == null, "꼬리표 없음");
        }

        private static void SettingsValues()
        {
            var fresh = SettingsSerializer.FromJson("{}");
            T.Eq(null, fresh.UpdateCheck, "없으면 아직 묻지 않음(null)");
            T.Eq(null, fresh.LastUpdateCheckUtc, "마지막 확인 없음");

            var s = new AppSettings { UpdateCheck = true, LastUpdateCheckUtc = new DateTime(2026, 12, 3, 10, 20, 30, DateTimeKind.Utc) };
            string json = SettingsSerializer.ToJson(s);
            T.True(json.Contains("\"updateCheck\": true") && json.Contains("\"lastUpdateCheck\": \"2026-12-03T10:20:30Z\""), "쓴 모양: " + json.Substring(0, Math.Min(400, json.Length)));
            var back = SettingsSerializer.FromJson(json, out var problems);
            T.Eq(true, back.UpdateCheck, "켬 왕복");
            T.Eq(s.LastUpdateCheckUtc, back.LastUpdateCheckUtc, "시각 왕복");
            T.Eq(DateTimeKind.Utc, back.LastUpdateCheckUtc.Value.Kind, "UTC로 읽음");
            T.Eq(0, problems.Count, "문제 없음");
            T.Eq(false, SettingsSerializer.FromJson("{\"updateCheck\": false}").UpdateCheck, "끔");
            T.Eq(null, SettingsSerializer.FromJson("{\"updateCheck\": null}").UpdateCheck, "null은 아직 안 물음");

            var bad = SettingsSerializer.FromJson("{\"updateCheck\": \"yes\", \"lastUpdateCheck\": \"어제\"}", out var badProblems);
            T.Eq(null, bad.UpdateCheck, "모양이 틀리면 다시 묻도록 null");
            T.Eq(null, bad.LastUpdateCheckUtc, "못 읽은 시각은 없음으로(곧 다시 확인)");
            T.Eq(2, badProblems.Count, "둘 다 문제로 알림: " + string.Join(", ", badProblems));

            int changed = 0;
            s.Changed += (o, e) => changed++;
            s.UpdateCheck = false;
            T.Eq(1, changed, "확인 여부를 바꾸면 저장");
            s.UpdateCheck = false;
            T.Eq(1, changed, "같은 값이면 저장 안 함");
        }

        // ---------------- 가짜 GitHub 서버 ----------------

        /// <summary>127.0.0.1의 아주 작은 HTTP 서버. 길마다 돌려줄 것을 정해 둔다(요청 하나에 연결 하나).</summary>
        internal sealed class FakeServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private volatile bool _stop;
            public readonly Dictionary<string, Func<byte[]>> Routes = new Dictionary<string, Func<byte[]>>();
            public readonly List<string> UserAgents = new List<string>();
            public readonly List<string> Paths = new List<string>();

            public FakeServer() : this(0) { }

            /// <summary>port 0이면 빈 포트를 고른다. 사용자 화면 업데이트 시험은 옛 판에 넣어 둔 고정 포트를 쓴다.</summary>
            public FakeServer(int port)
            {
                _listener = new TcpListener(IPAddress.Loopback, port);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _thread = new Thread(Loop) { IsBackground = true };
                _thread.Start();
            }

            public int Port { get; }
            public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

            public static byte[] Response(int code, string reason, byte[] body, string contentType = "application/octet-stream", string extraHeaders = "")
            {
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n{extraHeaders}\r\n");
                return head.Concat(body).ToArray();
            }

            public static byte[] JsonResponse(string json) => Response(200, "OK", Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8");

            public static byte[] Redirect(string location) => Response(302, "Found", new byte[0], "text/plain", "Location: " + location + "\r\n");

            private void Loop()
            {
                while (!_stop)
                {
                    TcpClient c;
                    try { c = _listener.AcceptTcpClient(); }
                    catch (SocketException) { return; }
                    catch (ObjectDisposedException) { return; }
                    ThreadPool.QueueUserWorkItem(_ => Serve(c));
                }
            }

            private void Serve(TcpClient c)
            {
                using (c)
                {
                    try
                    {
                        var stream = c.GetStream();
                        var head = new StringBuilder();
                        int b;
                        while ((b = stream.ReadByte()) >= 0)
                        {
                            head.Append((char)b);
                            if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n") break;
                        }
                        var lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
                        string path = lines[0].Split(' ').ElementAtOrDefault(1) ?? "";
                        string ua = lines.FirstOrDefault(l => l.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase));
                        lock (UserAgents)
                        {
                            Paths.Add(path);
                            if (ua != null) UserAgents.Add(ua.Substring("User-Agent:".Length).Trim());
                        }
                        Func<byte[]> route;
                        lock (Routes) Routes.TryGetValue(path, out route);
                        var resp = route != null ? route() : Response(404, "Not Found", Encoding.UTF8.GetBytes("{\"message\":\"Not Found\"}"), "application/json");
                        if (resp == null) return; // 답하지 않고 끊기
                        stream.Write(resp, 0, resp.Length);
                        stream.Flush();
                    }
                    catch (IOException) { }
                    catch (SocketException) { }
                }
            }

            public void Dispose()
            {
                _stop = true;
                _listener.Stop();
            }
        }

        internal static string Sha(byte[] data)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(data).Select(x => x.ToString("x2")));
        }

        private static string NewDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteDir(string dir)
        {
            for (int i = 0; i < 10; i++)
            {
                try { Directory.Delete(dir, true); break; }
                catch (IOException) { Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            try { Directory.Delete(Path.GetDirectoryName(dir)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static void DownloadCases()
        {
            string dir = NewDir();
            using (var server = new FakeServer())
            try
            {
                var svc = new UpdateService(server.Url("/api/latest"), server.Url("/dl/"), server.Url("/page"));
                byte[] good = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("HotMacro new build ", 9000))); // 약 170KB: 여러 번에 나눠 읽힘
                string exe = Path.Combine(dir, "HotMacro.exe");
                File.WriteAllText(exe, "old");

                // GitHub처럼 받기 주소가 저장 서버로 넘겨준다(302).
                server.Routes["/dl/v9.9.9/HotMacro.exe"] = () => FakeServer.Redirect(server.Url("/cdn/blob?sig=abc"));
                server.Routes["/cdn/blob?sig=abc"] = () => FakeServer.Response(200, "OK", good);
                server.Routes["/api/latest"] = () => FakeServer.JsonResponse(ReleaseJson("v9.9.9", url: server.Url("/dl/v9.9.9/HotMacro.exe"), size: good.Length, digest: "sha256:" + Sha(good)));

                var info = svc.FetchLatest();
                T.True(info != null && info.CanInstall, "가짜 서버의 릴리스를 읽음");
                string path = svc.Download(info, exe, CancellationToken.None);
                T.Eq(exe + ".download", path, "exe 옆 .download로 받음");
                T.True(File.ReadAllBytes(path).SequenceEqual(good), "받은 내용이 같음");
                T.Eq("old", File.ReadAllText(exe), "받기만 해서는 지금 exe를 건드리지 않음");
                T.True(server.UserAgents.Count >= 3 && server.UserAgents.All(u => u == UpdateService.UserAgent), "모든 요청에 앱 User-Agent: " + string.Join(" | ", server.UserAgents));
                File.Delete(path);

                // 지문이 틀림
                var wrongSha = new UpdateInfo { Version = info.Version, AssetUrl = info.AssetUrl, Size = good.Length, Sha256 = new string('a', 64) };
                var ex = Catch(() => svc.Download(wrongSha, exe, CancellationToken.None));
                T.True(ex != null && ex.Message.Contains("지문"), "지문이 틀리면 거절: " + ex?.Message);
                T.True(!File.Exists(exe + ".download"), "틀린 파일을 남기지 않음(지문)");

                // 알려 준 크기보다 큼·작음
                var smaller = new UpdateInfo { Version = info.Version, AssetUrl = info.AssetUrl, Size = good.Length - 1, Sha256 = info.Sha256 };
                ex = Catch(() => svc.Download(smaller, exe, CancellationToken.None));
                T.True(ex != null && ex.Message.Contains("크기보다 큽니다"), "보내온 것이 더 크면 거절: " + ex?.Message);
                T.True(!File.Exists(exe + ".download"), "틀린 파일을 남기지 않음(큼)");
                var bigger = new UpdateInfo { Version = info.Version, AssetUrl = info.AssetUrl, Size = good.Length + 10, Sha256 = info.Sha256 };
                ex = Catch(() => svc.Download(bigger, exe, CancellationToken.None));
                T.True(ex != null && ex.Message.Contains("크기가 다릅니다"), "덜 오면 거절: " + ex?.Message);
                T.True(!File.Exists(exe + ".download"), "틀린 파일을 남기지 않음(작음)");

                // 받는 주소가 정한 곳이 아님
                var elsewhere = new UpdateInfo { Version = info.Version, AssetUrl = server.Url("/cdn/blob?sig=abc"), Size = good.Length, Sha256 = info.Sha256 };
                ex = Catch(() => svc.Download(elsewhere, exe, CancellationToken.None));
                T.True(ex != null, "정한 주소 밖에서는 받지 않음");

                // 남아 있던 .download는 새로 받기 전에 지움
                File.WriteAllText(exe + ".download", "stale");
                path = svc.Download(info, exe, CancellationToken.None);
                T.True(File.ReadAllBytes(path).SequenceEqual(good), "남은 파일을 덮어 새로 받음");
            }
            finally
            {
                DeleteDir(dir);
            }
        }

        private static UpdateException Catch(Action a)
        {
            try { a(); return null; }
            catch (UpdateException ex) { return ex; }
        }

        private static void ErrorMessages()
        {
            using (var server = new FakeServer())
            {
                var svc = new UpdateService(server.Url("/api/latest"), server.Url("/dl/"), server.Url("/page")) { TimeoutMs = 600 };
                server.Routes["/api/latest"] = () => FakeServer.Response(403, "Forbidden", Encoding.UTF8.GetBytes("{\"message\":\"API rate limit exceeded\"}"), "application/json");
                var ex = Catch(() => svc.FetchLatest());
                T.True(ex != null && ex.Message.Contains("호출 한도"), "403은 호출 한도: " + ex?.Message);

                server.Routes["/api/latest"] = () => FakeServer.Response(404, "Not Found", new byte[0]);
                ex = Catch(() => svc.FetchLatest());
                T.True(ex != null && ex.Message.Contains("찾지 못했습니다"), "404: " + ex?.Message);

                server.Routes["/api/latest"] = () => FakeServer.Response(500, "Server Error", new byte[0]);
                ex = Catch(() => svc.FetchLatest());
                T.True(ex != null && ex.Message.Contains("500"), "500: " + ex?.Message);

                server.Routes["/api/latest"] = () => FakeServer.JsonResponse("<html>");
                ex = Catch(() => svc.FetchLatest());
                T.True(ex != null && ex.Message.Contains("읽지 못했습니다"), "JSON이 아님: " + ex?.Message);

                server.Routes["/api/latest"] = () => { Thread.Sleep(2500); return FakeServer.JsonResponse("{}"); };
                var sw = Stopwatch.StartNew();
                ex = Catch(() => svc.FetchLatest());
                T.True(ex != null && ex.Message.Contains("제때"), "늦으면 시간 초과: " + ex?.Message);
                T.True(sw.ElapsedMilliseconds < 2400, $"시간 초과는 정한 시간 안에 끝남({sw.ElapsedMilliseconds}ms)");
            }

            // 아무도 듣지 않는 포트
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            var dead = new UpdateService($"http://127.0.0.1:{port}/api", $"http://127.0.0.1:{port}/dl/", "http://127.0.0.1/") { TimeoutMs = 3000 };
            var e2 = Catch(() => dead.FetchLatest());
            T.True(e2 != null && e2.Message.Contains("접속하지 못했습니다"), "접속 실패: " + e2?.Message);
        }

        private static void AssemblyChecks()
        {
            string dir = NewDir();
            try
            {
                string me = typeof(UpdateService).Assembly.Location; // 시험 폴더에 복사된 HotMacro.exe
                UpdateService.CheckAssembly(me, UpdateService.CurrentVersion); // 같은 판이면 통과
                var ex = Catch(() => UpdateService.CheckAssembly(me, new Version(9, 9, 9)));
                T.True(ex != null && ex.Message.Contains("릴리스 번호"), "릴리스 번호와 안의 버전이 다르면 거절(같은 알림 되풀이 막기): " + ex?.Message);
                ex = Catch(() => UpdateService.CheckAssembly(typeof(UpdateTests).Assembly.Location, UpdateService.CurrentVersion));
                T.True(ex != null && ex.Message.Contains("HotMacro 실행 파일이 아닙니다"), "다른 .NET 프로그램은 거절: " + ex?.Message);
                string junk = Path.Combine(dir, "junk.exe");
                File.WriteAllBytes(junk, Encoding.ASCII.GetBytes("MZ not really a program"));
                ex = Catch(() => UpdateService.CheckAssembly(junk, UpdateService.CurrentVersion));
                T.True(ex != null && ex.Message.Contains("HotMacro 실행 파일이 아닙니다"), "깨진 파일은 거절: " + ex?.Message);
                string native = Path.Combine(Environment.SystemDirectory, "PING.EXE");
                ex = Catch(() => UpdateService.CheckAssembly(native, UpdateService.CurrentVersion));
                T.True(ex != null && ex.Message.Contains("HotMacro 실행 파일이 아닙니다"), ".NET이 아닌 프로그램은 거절: " + ex?.Message);

                // Prepare: 받고 → 안을 확인하고 → 틀리면 받은 파일을 지움
                using (var server = new FakeServer())
                {
                    var svc = new UpdateService(server.Url("/api/latest"), server.Url("/dl/"), server.Url("/page"));
                    byte[] real = File.ReadAllBytes(me);
                    server.Routes["/dl/HotMacro.exe"] = () => FakeServer.Response(200, "OK", real);
                    string exe = Path.Combine(dir, "HotMacro.exe");
                    File.WriteAllText(exe, "old");
                    var info = new UpdateInfo { Version = UpdateService.CurrentVersion, AssetUrl = server.Url("/dl/HotMacro.exe"), Size = real.Length, Sha256 = Sha(real) };
                    string ready = svc.Prepare(info, exe, CancellationToken.None);
                    T.True(File.Exists(ready), "판이 맞으면 바꿔 끼울 준비 완료");
                    File.Delete(ready);
                    var wrongTag = new UpdateInfo { Version = new Version(9, 9, 9), AssetUrl = info.AssetUrl, Size = info.Size, Sha256 = info.Sha256 };
                    ex = Catch(() => svc.Prepare(wrongTag, exe, CancellationToken.None));
                    T.True(ex != null && !File.Exists(exe + ".download"), "판이 틀리면 받은 파일을 지움: " + ex?.Message);
                    T.Eq("old", File.ReadAllText(exe), "지금 exe는 그대로");
                }
            }
            finally
            {
                DeleteDir(dir);
            }
        }

        // ---------------- 바꿔 끼우기 ----------------

        private static void SwapCases()
        {
            string dir = NewDir();
            Process running = null;
            FileStream holder = null;
            try
            {
                string exe = Path.Combine(dir, "HotMacro.exe");
                File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
                // 실제로 돌고 있는 exe를 바꿔 끼운다(돌고 있는 파일은 지우거나 덮을 수 없지만 이름은 바꿀 수 있다).
                running = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                Thread.Sleep(300);
                T.True(!running.HasExited, "바꿔 끼울 exe가 돌고 있음");
                T.True(!UpdateService.TryDelete(exe), "돌고 있는 exe는 지울 수 없음(실험 전제)");

                File.WriteAllText(exe + ".download", "new build");
                string old = UpdateService.Swap(exe, exe + ".download");
                T.Eq(exe + ".old", old, "전 판은 .old로");
                T.Eq("new build", File.ReadAllText(exe), "제 이름에 새 판");
                T.True(!File.Exists(exe + ".download"), "받은 파일은 옮겨짐");
                T.True(!running.HasExited, "돌던 프로그램은 그대로");

                // .old가 이미 있으면(돌고 있는 앞 판이든 사용자가 둔 사본이든) 지우지 않고 시각 붙은 이름으로
                File.WriteAllText(exe + ".download", "newer build");
                string old2 = UpdateService.Swap(exe, exe + ".download");
                T.True(old2.StartsWith(exe + ".old-", StringComparison.Ordinal), "있는 .old는 두고 시각 붙은 이름: " + Path.GetFileName(old2));
                T.Eq("newer build", File.ReadAllText(exe), "새것");
                T.True(File.Exists(old), "먼저 있던 .old는 그대로");
                T.Eq("new build", File.ReadAllText(old2), "시각 붙은 이름에 바로 앞 판");

                // 새 판이 뜬 뒤 치우기: 넘겨받은 그 파일과 받다 남은 .download만
                File.WriteAllText(exe + ".download", "stale");
                File.WriteAllText(exe + ".old.txt", "user file");
                T.True(!UpdateService.CleanupAfterUpdate(exe, old, attempts: 1), "돌고 있는 전 판은 못 지움(그대로 둠)");
                T.True(!File.Exists(exe + ".download"), "받다 남은 파일은 지움");
                T.True(UpdateService.CleanupAfterUpdate(exe, old2, attempts: 1), "넘겨받은 전 판은 지움");
                T.True(!File.Exists(old2) && File.Exists(old) && File.Exists(exe + ".old.txt"), "넘겨받지 않은 파일은 건드리지 않음");

                running.Kill();
                running.WaitForExit(5000);
                running.Dispose();
                running = null;
                T.True(UpdateService.CleanupAfterUpdate(exe, old, attempts: 5, waitMs: 200), "끝난 뒤에는 지움");
                T.True(!File.Exists(old), ".old 없음");

                // 넣기가 실패하면 되돌림(받은 파일이 사라졌다: 백신이 치운 경우)
                File.WriteAllText(exe, "current");
                var ex = Catch(() => UpdateService.Swap(exe, exe + ".download"));
                T.True(ex != null && ex.Message.Contains("되돌렸습니다"), "되돌렸다고 알림: " + ex?.Message);
                T.Eq("current", File.ReadAllText(exe), "지금 판 그대로");
                T.True(!File.Exists(exe + ".old"), ".old가 남지 않음");

                // 이름 바꾸기부터 실패(다른 프로그램이 지우기 공유 없이 잡고 있음)
                File.WriteAllText(exe + ".download", "new");
                holder = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
                ex = Catch(() => UpdateService.Swap(exe, exe + ".download"));
                T.True(ex != null && ex.Message.Contains("그대로입니다"), "이름을 못 바꾸면 그대로: " + ex?.Message);
                T.True(!File.Exists(exe + ".download"), "받은 파일은 지움");
                holder.Dispose();
                holder = null;
                T.Eq("current", File.ReadAllText(exe), "지금 판 그대로(잡힘)");

                // 새 판을 띄우지 못했을 때 되돌리기
                File.WriteAllText(exe + ".download", "broken new");
                old = UpdateService.Swap(exe, exe + ".download");
                UpdateService.UndoSwap(exe, old);
                T.Eq("current", File.ReadAllText(exe), "전 판이 제 이름으로 돌아옴");
                T.True(!File.Exists(old) && !File.Exists(exe + ".download"), "새 파일·전 판 사본이 남지 않음");

                // 백신이 새 파일을 치운 뒤 되돌리기(제 이름 자리가 이미 비어 있음)
                File.WriteAllText(exe + ".download", "quarantined new");
                old = UpdateService.Swap(exe, exe + ".download");
                File.Delete(exe);
                UpdateService.UndoSwap(exe, old);
                T.Eq("current", File.ReadAllText(exe), "새 파일이 사라졌어도 전 판을 제 이름으로");
                T.True(!File.Exists(old), ".old가 남지 않음(치운 뒤)");

                // 이름이 바뀐 exe(브라우저가 붙인 '(1)')도 제 이름 기준으로
                string renamed = Path.Combine(dir, "HotMacro (1).exe");
                File.WriteAllText(renamed, "a");
                File.WriteAllText(renamed + ".download", "b");
                string renamedOld = UpdateService.Swap(renamed, renamed + ".download");
                T.Eq("b", File.ReadAllText(renamed), "바뀐 이름 그대로 새 판");
                T.Eq(renamed + ".old", renamedOld, "그 이름의 .old");
            }
            finally
            {
                holder?.Dispose();
                if (running != null)
                {
                    try { running.Kill(); running.WaitForExit(5000); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                    running.Dispose();
                }
                DeleteDir(dir);
            }
        }

        // ---------------- 다시 시작 ----------------

        private static void UpdatedArgRules()
        {
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroArgs");
            string exe = Path.Combine(dir, "HotMacro.exe");
            string Parse(params string[] args) => UpdateService.ParseUpdatedArg(args, exe);
            T.Eq(exe + ".old", Parse("--wait", "--updated", exe + ".old"), "같은 폴더 .old");
            T.Eq(exe + ".old-20261203214000", Parse("--wait", "--UPDATED", exe + ".old-20261203214000"), "시각 붙은 이름(대소문자 무시)");
            T.Eq(exe + ".old-20261203214000-2", Parse("--updated", exe + ".old-20261203214000-2"), "겹쳐 번호 붙은 이름");
            T.Eq(null, Parse("--wait"), "인자 없음(관리자 권한 다시 시작)");
            T.Eq(null, Parse("--wait", "--updated"), "경로 없음");
            T.Eq(null, Parse("--updated", Path.Combine(Path.GetTempPath(), "HotMacro.exe.old")), "다른 폴더");
            T.Eq(null, Parse("--updated", Path.Combine(dir, "settings.json")), "다른 이름");
            T.Eq(null, Parse("--updated", exe), "exe 자신");
            T.Eq(null, Parse("--updated", exe + ".old.txt"), ".old 뒤 다른 꼬리");
            T.Eq(null, Parse("--updated", exe + ".oldx"), ".old 뒤 바로 글자");
            T.Eq(null, Parse("--updated", Path.Combine(dir, "sub", "..", "..", "HotMacro.exe.old")), "..로 다른 폴더");
            T.Eq(exe + ".old", Parse("--updated", Path.Combine(dir, "sub", "..", "HotMacro.exe.old")), "..로 같은 폴더면 받아들임(전체 경로로)");
            T.Eq(null, Parse("--updated", "bad|path"), "경로로 못 읽는 글");
        }

        /// <summary>
        /// 실제 HotMacro.exe를 임시 폴더(휴대 모드, 확인 꺼 둠)에 두고: 앞 실행 A를 띄움 → 전 판 파일(.old)을 흉내 내 둠 →
        /// StartRestarted로 B(--wait)를 띄움 → A를 닫음 → B가 A가 끝난 뒤 자리를 잡고 살아 있으며 .old를 치우는지 본다.
        /// </summary>
        private static void RestartHandoff()
        {
            string dir = NewDir();
            var started = new List<Process>();
            try
            {
                string exe = Path.Combine(dir, "HotMacro.exe");
                File.Copy(typeof(UpdateService).Assembly.Location, exe);
                var settings = AppSettings.CreateDefault();
                settings.UpdateCheck = false; // 처음 실행 질문 상자가 뜨지 않게
                settings.Macros[0].Hotkey = KeyCombo.None; // 이 PC의 다른 단축키와 겹치지 않게
                settings.StopAllHotkey = KeyCombo.None;
                File.WriteAllText(Path.Combine(dir, "HotMacro.settings.json"), SettingsSerializer.ToJson(settings), new UTF8Encoding(false));

                var a = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
                started.Add(a);
                // 세션 0에서는 창이 떠도 '보이는 창'이 아니라 MainWindowHandle이 0이다: PID와 제목으로 찾는다.
                IntPtr winA = IntPtr.Zero;
                T.True(WaitFor(() => (winA = FindMainWindow(a.Id)) != IntPtr.Zero, 15000), "앞 실행 A의 창이 뜸");

                File.WriteAllText(exe + ".old", "previous version");
                File.WriteAllText(exe + ".old-20261203120000", "older backup"); // 넘겨받지 않은 사본은 남아야 한다
                var b = UpdateService.StartRestarted(exe, exe + ".old");
                int pidB = b.Id;
                started.Add(b);
                Thread.Sleep(1500);
                T.True(!b.HasExited, "B는 A가 끝나기를 기다림(--wait)");
                T.True(FindMainWindow(pidB) == IntPtr.Zero, "A가 도는 동안 B는 창을 띄우지 않음");
                T.True(File.Exists(exe + ".old"), "A가 도는 동안 .old는 그대로");

                T.True(PostMessage(winA, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero), "A에 닫기 보냄");
                T.True(a.WaitForExit(15000), "A가 끝남");
                IntPtr winB = IntPtr.Zero;
                T.True(WaitFor(() => b.HasExited || (winB = FindMainWindow(pidB)) != IntPtr.Zero, 20000) && !b.HasExited, "A가 끝난 뒤 B가 창을 띄우고 살아 있음");
                T.True(WaitFor(() => !File.Exists(exe + ".old"), 15000), "B가 넘겨받은 전 판 파일(.old)을 치움");
                T.True(File.Exists(exe + ".old-20261203120000"), "넘겨받지 않은 사본은 그대로");
                // 상태 줄 글은 UI 자동화로 읽는다(세션 0에서도 된다).
                string status = null;
                WaitFor(() => (status = FindText(winB, "업데이트했습니다")) != null, 10000);
                T.True(status != null && status.Contains(UpdateService.Short(UpdateService.CurrentVersion)), "B 상태 줄에 업데이트했다는 알림: " + status);
                Thread.Sleep(1000);
                T.True(!b.HasExited, "B가 계속 돎");
                T.True(PostMessage(winB, 0x0010, IntPtr.Zero, IntPtr.Zero) && b.WaitForExit(15000), "B도 닫힘");
                T.True(!File.Exists(Path.Combine(dir, "error.log")), "오류 기록 없음");
            }
            finally
            {
                foreach (var p in started)
                {
                    try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                    p.Dispose();
                }
                DeleteDir(dir);
            }
        }

        /// <summary>그 프로세스의 WPF 주 창(제목이 HotMacro로 시작). 세션 0에서도 찾는다.</summary>
        internal static IntPtr FindMainWindow(int pid)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint wp);
                if (wp != (uint)pid) return true;
                var title = new StringBuilder(256);
                var cls = new StringBuilder(256);
                GetWindowText(h, title, title.Capacity);
                GetClassName(h, cls, cls.Capacity);
                if (!title.ToString().StartsWith("HotMacro", StringComparison.Ordinal) || !cls.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>창 안에서 그 글로 시작하는 글 요소를 UI 자동화로 찾는다(없으면 null).</summary>
        internal static string FindText(IntPtr window, string prefix)
        {
            try
            {
                var root = System.Windows.Automation.AutomationElement.FromHandle(window);
                var cond = new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Text);
                foreach (System.Windows.Automation.AutomationElement el in root.FindAll(System.Windows.Automation.TreeScope.Descendants, cond))
                {
                    string name = el.Current.Name;
                    if (name != null && name.StartsWith(prefix, StringComparison.Ordinal)) return name;
                }
            }
            catch (System.Windows.Automation.ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            return null;
        }

        private delegate bool EnumWindowsProc(IntPtr h, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int max);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder text, int max);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr wParam, IntPtr lParam);

        private static bool WaitFor(Func<bool> cond, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (cond()) return true;
                Thread.Sleep(100);
            }
            return cond();
        }
    }
}
