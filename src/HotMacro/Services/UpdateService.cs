using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace HotMacro.Services
{
    /// <summary>GitHub 최신 릴리스에서 찾은 판.</summary>
    public sealed class UpdateInfo
    {
        public Version Version { get; set; }
        public string Tag { get; set; }
        /// <summary>받을 첨부 주소. 조건에 맞는 첨부가 없으면 null(받기 페이지로만 안내).</summary>
        public string AssetUrl { get; set; }
        public long Size { get; set; }
        /// <summary>GitHub가 알려 준 첨부 파일의 SHA-256(소문자 16진수 64자).</summary>
        public string Sha256 { get; set; }

        /// <summary>자동으로 받아 바꿔 끼울 수 있다(주소·크기·지문이 다 있다).</summary>
        public bool CanInstall => AssetUrl != null && Size > 0 && Sha256 != null;

        public string VersionText => UpdateService.Short(Version);
    }

    /// <summary>업데이트를 끝까지 하지 못한 까닭(사용자에게 보일 말).</summary>
    public sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// 새 판 확인·받기·바꿔 끼우기. GitHub 최신 릴리스(미리 보기 제외)의 HotMacro.exe를
    /// GitHub가 알려 준 크기·SHA-256과 맞춰 보고, 안에 적힌 판 번호가 릴리스 번호와 같을 때만 쓴다.
    /// 이 확인은 받다가 깨진 파일을 막을 뿐, 저장소 계정이 털려 올라온 가짜 판은 막지 못한다(사용자가 '업데이트'를 눌러야만 바꾼다).
    /// </summary>
    public sealed class UpdateService
    {
        /// <summary>실제로 쓰는 곳: libu1129/HotMacro 저장소.</summary>
        public static readonly UpdateService GitHub = new UpdateService(
            "https://api.github.com/repos/libu1129/HotMacro/releases/latest",
            "https://github.com/libu1129/HotMacro/releases/download/",
            "https://github.com/libu1129/HotMacro/releases/latest");

        /// <summary>시험은 가짜 서버 주소로 만든다(실행 인자·환경 변수로는 바꿀 수 없다).</summary>
        internal UpdateService(string apiUrl, string downloadPrefix, string pageUrl)
        {
            ApiUrl = apiUrl ?? throw new ArgumentNullException(nameof(apiUrl));
            DownloadPrefix = downloadPrefix ?? throw new ArgumentNullException(nameof(downloadPrefix));
            PageUrl = pageUrl ?? throw new ArgumentNullException(nameof(pageUrl));
        }

        public string ApiUrl { get; }
        /// <summary>첨부를 받을 주소는 이것으로 시작해야 한다(다른 곳의 파일은 받지 않는다).</summary>
        public string DownloadPrefix { get; }
        /// <summary>자동으로 못 할 때 여는 받기 페이지.</summary>
        public string PageUrl { get; }
        public string AssetName { get; } = "HotMacro.exe";
        internal int TimeoutMs { get; set; } = 15000;

        /// <summary>받는 파일 크기 상한(이보다 크다고 하면 받지 않는다).</summary>
        public const long MaxAssetBytes = 50L * 1024 * 1024;

        /// <summary>하루 한 번만 확인한다.</summary>
        public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

        public static string UserAgent => "HotMacro/" + Short(CurrentVersion) + " (update check)";

        /// <summary>지금 돌고 있는 판(주.부.빌드).</summary>
        public static Version CurrentVersion => Trim(typeof(UpdateService).Assembly.GetName().Version);

        public static string Short(Version v) => v == null ? "" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

        private static Version Trim(Version v) => v == null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        /// <summary>확인할 때가 됐나: 한 번도 안 했거나, 하루가 지났거나, 시계가 뒤로 가서 마지막 확인이 앞날이면.</summary>
        public static bool IsDue(DateTime? lastUtc, DateTime nowUtc)
            => lastUtc == null || nowUtc - lastUtc.Value >= CheckInterval || lastUtc.Value > nowUtc + TimeSpan.FromMinutes(5);

        /// <summary>"v1.0.2"·"1.0.2" → 1.0.2. 꼬리가 붙은 미리 보기 이름("v1.1.0-rc1")이나 이상한 이름은 null.</summary>
        public static Version ParseTagVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string t = tag.Trim();
            if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t.Substring(1);
            foreach (char c in t)
                if (!(c >= '0' && c <= '9') && c != '.') return null;
            return Version.TryParse(t, out var v) ? Trim(v) : null;
        }

        /// <summary>주.부.빌드로만 비교한다(1.0.10 > 1.0.9).</summary>
        public static bool IsNewer(Version remote, Version current)
            => remote != null && current != null && Trim(remote) > Trim(current);

        /// <summary>최신 릴리스를 읽는다. 쓸 만한 판이 없으면 null, 접속·형식 문제는 UpdateException.</summary>
        public UpdateInfo FetchLatest()
        {
            string json;
            try
            {
                var req = CreateRequest(ApiUrl);
                req.Accept = "application/vnd.github+json";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream() ?? Stream.Null, Encoding.UTF8))
                    json = sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                throw new UpdateException(Describe(ex), ex);
            }
            catch (IOException ex)
            {
                throw new UpdateException("GitHub에서 읽다가 끊겼습니다: " + ex.Message, ex);
            }
            return ParseLatest(json);
        }

        /// <summary>
        /// GitHub 'latest release' 응답을 읽는다. 판 번호를 못 읽거나 미리 보기면 null.
        /// 받을 첨부가 조건(이름·이 저장소 주소·크기·sha256 지문)에 안 맞으면 판 번호만 담는다(CanInstall=false).
        /// </summary>
        public UpdateInfo ParseLatest(string json)
        {
            object parsed;
            try { parsed = Json.Parse(json ?? ""); }
            catch (FormatException ex) { throw new UpdateException("GitHub 응답을 읽지 못했습니다.", ex); }
            if (!(parsed is Dictionary<string, object> root)) throw new UpdateException("GitHub 응답 모양이 다릅니다.");
            if (root.TryGetValue("draft", out var d) && d is bool draft && draft) return null;
            if (root.TryGetValue("prerelease", out var p) && p is bool pre && pre) return null;
            string tag = root.TryGetValue("tag_name", out var t) ? t as string : null;
            var version = ParseTagVersion(tag);
            if (version == null) return null;

            var info = new UpdateInfo { Version = version, Tag = tag };
            if (!(root.TryGetValue("assets", out var a) && a is List<object> assets)) return info;
            foreach (var item in assets)
            {
                if (!(item is Dictionary<string, object> asset)) continue;
                string name = asset.TryGetValue("name", out var n) ? n as string : null;
                if (!string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                string url = asset.TryGetValue("browser_download_url", out var u) ? u as string : null;
                if (url == null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) return info;
                if (!(asset.TryGetValue("size", out var s) && s is double size && size > 0 && size <= MaxAssetBytes && size == Math.Floor(size))) return info;
                string sha = ParseDigest(asset.TryGetValue("digest", out var g) ? g as string : null);
                if (sha == null) return info; // 지문이 없으면 맞춰 볼 수 없어 자동으로는 받지 않는다(받기 페이지로)
                info.AssetUrl = url;
                info.Size = (long)size;
                info.Sha256 = sha;
                return info;
            }
            return info;
        }

        /// <summary>"sha256:64자 16진수" → 소문자 64자. 다른 모양이면 null.</summary>
        public static string ParseDigest(string digest)
        {
            const string prefix = "sha256:";
            if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string hex = digest.Substring(prefix.Length).ToLowerInvariant();
            if (hex.Length != 64) return null;
            foreach (char c in hex)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return null;
            return hex;
        }

        /// <summary>
        /// 받기 → 확인(크기·지문·안에 적힌 판). 바꿔 끼울 준비가 된 '이름.download' 경로를 돌려준다.
        /// 실패하면 받은 파일을 지우고 UpdateException(지금 판은 그대로다). 바꿔 끼우기(Swap)는 부르는 쪽이 한다.
        /// </summary>
        public string Prepare(UpdateInfo info, string exePath, CancellationToken ct)
        {
            string downloaded = Download(info, exePath, ct);
            try
            {
                CheckAssembly(downloaded, info.Version);
            }
            catch
            {
                TryDelete(downloaded);
                throw;
            }
            return downloaded;
        }

        /// <summary>
        /// exe 옆에 '이름.download'로 받고 크기·SHA-256을 맞춰 본 뒤 그 경로를 돌려준다.
        /// 맞지 않거나 실패하면 받던 파일을 지우고 UpdateException.
        /// </summary>
        public string Download(UpdateInfo info, string exePath, CancellationToken ct)
        {
            if (info == null) throw new ArgumentNullException(nameof(info));
            if (!info.CanInstall || !info.AssetUrl.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                throw new UpdateException("자동으로 받을 수 있는 파일이 릴리스에 없습니다.");
            string temp = exePath + ".download";
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
                var req = CreateRequest(info.AssetUrl);
                req.Accept = "application/octet-stream";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var src = resp.GetResponseStream() ?? Stream.Null)
                using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sha = SHA256.Create())
                {
                    var buf = new byte[64 * 1024];
                    long total = 0;
                    int read;
                    while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        total += read;
                        if (total > info.Size) throw new UpdateException("받은 파일이 GitHub가 알려 준 크기보다 큽니다.");
                        dst.Write(buf, 0, read);
                        sha.TransformBlock(buf, 0, read, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    if (total != info.Size) throw new UpdateException($"받은 크기가 다릅니다({total:N0} / {info.Size:N0}바이트).");
                    if (!string.Equals(ToHex(sha.Hash), info.Sha256, StringComparison.Ordinal))
                        throw new UpdateException("받은 파일의 지문(SHA-256)이 GitHub가 알려 준 것과 다릅니다.");
                }
                return temp;
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                if (ex is UpdateException || ex is OperationCanceledException) throw;
                if (ex is WebException we) throw new UpdateException(Describe(we), we);
                if (ex is UnauthorizedAccessException) throw new UpdateException("HotMacro가 있는 폴더에 파일을 쓸 수 없습니다(권한).", ex);
                if (ex is IOException) throw new UpdateException("받은 파일을 쓰지 못했습니다: " + ex.Message, ex);
                throw;
            }
        }

        /// <summary>받은 exe가 HotMacro이고 안에 적힌 판이 릴리스 번호와 같은지 본다(다르면 바꿔도 같은 알림이 되풀이된다).</summary>
        public static void CheckAssembly(string path, Version expected)
        {
            AssemblyName name;
            try
            {
                name = AssemblyName.GetAssemblyName(path);
            }
            catch (Exception ex) when (ex is BadImageFormatException || ex is FileLoadException || ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new UpdateException("받은 파일이 HotMacro 실행 파일이 아닙니다.", ex);
            }
            if (!string.Equals(name.Name, "HotMacro", StringComparison.Ordinal))
                throw new UpdateException("받은 파일이 HotMacro 실행 파일이 아닙니다.");
            if (Trim(name.Version) != Trim(expected))
                throw new UpdateException($"받은 파일 안의 버전({Short(name.Version)})이 릴리스 번호({Short(expected)})와 다릅니다.");
        }

        /// <summary>
        /// 실행 중인 exe를 '이름.old'로 바꾸고 받은 파일을 제 이름으로 옮긴다(윈도우는 실행 중인 파일의 이름 바꾸기는 허락한다).
        /// '이름.old'가 이미 있으면(사용자가 둔 사본일 수 있다) 지우지 않고 '이름.old-시각'을 쓴다.
        /// 두 번째가 실패하면 첫 번째를 되돌린다. 실패하면 받은 파일은 지우고, 남은 상태를 담아 UpdateException.
        /// </summary>
        public static string Swap(string exePath, string downloadedPath)
        {
            string old = FreeOldPath(exePath);
            try
            {
                File.Move(exePath, old);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                TryDelete(downloadedPath);
                throw new UpdateException("지금 실행 파일의 이름을 바꾸지 못했습니다(지금 버전은 그대로입니다): " + ex.Message, ex);
            }
            try
            {
                MoveWithRetry(downloadedPath, exePath);
                return old;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                TryDelete(downloadedPath);
                try
                {
                    File.Move(old, exePath);
                }
                catch (Exception back) when (back is IOException || back is UnauthorizedAccessException)
                {
                    throw new UpdateException(RestoreHint(exePath, old, "새 파일을 넣지 못했고 되돌리기도 실패했습니다."), back);
                }
                throw new UpdateException("새 파일을 넣지 못해 전 버전으로 되돌렸습니다: " + ex.Message, ex);
            }
        }

        /// <summary>전 판을 옮길 이름: '이름.old'가 비었으면 그것, 아니면 '이름.old-시각'(겹치면 '-2'…). 있는 파일은 건드리지 않는다.</summary>
        internal static string FreeOldPath(string exePath)
        {
            string old = exePath + ".old";
            if (!File.Exists(old)) return old;
            string stamped = exePath + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string candidate = stamped;
            for (int i = 2; File.Exists(candidate); i++) candidate = stamped + "-" + i.ToString(CultureInfo.InvariantCulture);
            return candidate;
        }

        /// <summary>
        /// 바꿔 끼웠지만 새 판이 뜨지 못했을 때: 새 파일을 치우고 전 판을 제 이름으로 되돌린다.
        /// 방금 끝난 새 판 프로세스가 파일을 아직 놓지 않았을 수 있어 몇 번 다시 해 본다.
        /// </summary>
        public static void UndoSwap(string exePath, string oldPath)
        {
            string failed = exePath + ".download";
            try
            {
                TryDelete(failed);
                if (File.Exists(exePath)) MoveWithRetry(exePath, failed); // 백신이 새 파일을 치웠으면 자리가 이미 비어 있다
                MoveWithRetry(oldPath, exePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new UpdateException(RestoreHint(exePath, oldPath, "새 버전을 실행하지 못했고 전 버전으로 되돌리지도 못했습니다."), ex);
            }
            TryDelete(failed);
        }

        private static string RestoreHint(string exePath, string oldPath, string what)
            => $"{what} 탐색기에서 '{Path.GetFileName(oldPath)}' 파일의 이름을 '{Path.GetFileName(exePath)}'(으)로 바꾸면 전 버전으로 돌아갑니다.\n폴더: {Path.GetDirectoryName(exePath)}";

        /// <summary>업데이트로 다시 시작할 때 새 판에 넘기는 인자: 옮겨 둔 전 판 경로(새 판이 뜬 뒤 그 파일만 지운다).</summary>
        public const string UpdatedArg = "--updated";

        /// <summary>
        /// 새 판으로 다시 시작: 앞 실행이 끝나기를 기다리게(--wait) 같은 권한으로 띄운다. 옮겨 둔 전 판 경로를 함께 넘긴다
        /// (옛 판은 모르는 인자를 무시한다). 띄운 프로세스를 돌려준다(부르는 쪽이 Dispose).
        /// </summary>
        public static Process StartRestarted(string exePath, string oldPath)
        {
            var p = Process.Start(new ProcessStartInfo(exePath, "--wait " + UpdatedArg + " \"" + oldPath + "\"")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            });
            if (p == null) throw new InvalidOperationException("새 프로세스를 만들지 못했습니다.");
            return p;
        }

        /// <summary>
        /// 실행 인자에서 '--updated 전 판 경로'를 읽는다. 그 경로가 이 exe와 같은 폴더의 '이름.old' 또는 '이름.old-…'일 때만
        /// 전체 경로를 돌려주고, 아니면 null(엉뚱한 파일을 지우지 않게).
        /// </summary>
        public static string ParseUpdatedArg(string[] args, string exePath)
        {
            if (args == null || string.IsNullOrEmpty(exePath)) return null;
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (!string.Equals(args[i], UpdatedArg, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string full = Path.GetFullPath(args[i + 1]);
                    string exeFull = Path.GetFullPath(exePath);
                    if (!string.Equals(Path.GetDirectoryName(full), Path.GetDirectoryName(exeFull), StringComparison.OrdinalIgnoreCase)) return null;
                    string name = Path.GetFileName(full), exeName = Path.GetFileName(exeFull);
                    if (!name.StartsWith(exeName + ".old", StringComparison.OrdinalIgnoreCase)) return null;
                    string rest = name.Substring(exeName.Length + 4);
                    if (rest.Length > 0 && (rest[0] != '-' || rest.Length > 40)) return null;
                    foreach (char c in rest)
                        if (c != '-' && !(c >= '0' && c <= '9')) return null;
                    return full;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is System.Security.SecurityException)
                {
                    return null;
                }
            }
            return null;
        }

        /// <summary>
        /// 업데이트로 뜬 새 판이 창을 그린 뒤: 옮겨 둔 전 판과 남은 '이름.download'를 지운다. 앞 실행이 막 끝나
        /// 전 판 파일을 아직 놓지 않았을 수 있어 몇 번 기다리며 다시 해 본다. 다 지웠으면 true(못 지운 것은 그대로 둔다).
        /// </summary>
        public static bool CleanupAfterUpdate(string exePath, string oldPath, int attempts = 5, int waitMs = 1000)
        {
            for (int i = 1; ; i++)
            {
                bool all = TryDelete(oldPath) & TryDelete(exePath + ".download");
                if (all || i >= attempts) return all;
                Thread.Sleep(waitMs);
            }
        }

        /// <summary>기본 브라우저로 받기 페이지를 연다. 못 열면 false.</summary>
        public bool OpenPage()
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(PageUrl) { UseShellExecute = true })) { }
                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is FileNotFoundException)
            {
                return false;
            }
        }

        private HttpWebRequest CreateRequest(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Timeout = TimeoutMs;
            req.ReadWriteTimeout = TimeoutMs;
            req.AllowAutoRedirect = true; // GitHub 받기 주소는 GitHub 저장 서버로 넘겨준다
            return req;
        }

        private static string Describe(WebException ex)
        {
            if (ex.Response is HttpWebResponse r)
            {
                int code = (int)r.StatusCode;
                if (code == 403 || code == 429) return "GitHub가 잠시 확인을 막았습니다(호출 한도). 나중에 다시 해 보세요.";
                if (code == 404) return "GitHub에서 릴리스를 찾지 못했습니다.";
                return $"GitHub가 오류로 답했습니다({code}).";
            }
            if (ex.Status == WebExceptionStatus.Timeout) return "GitHub가 제때 답하지 않았습니다(인터넷 연결을 확인하세요).";
            return "GitHub에 접속하지 못했습니다(인터넷 연결을 확인하세요).";
        }

        private static void MoveWithRetry(string from, string to, int attempts = 6)
        {
            for (int i = 1; ; i++)
            {
                try
                {
                    File.Move(from, to);
                    return;
                }
                // 백신이 방금 받은 파일을 검사하며 잠깐 잡고 있을 수 있다
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && i < attempts && File.Exists(from) && !File.Exists(to))
                {
                    Thread.Sleep(150 * i);
                }
            }
        }

        internal static bool TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
