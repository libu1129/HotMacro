using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using HotMacro.Model;

namespace HotMacro.Services
{
    /// <summary>
    /// 설정 파일 읽기·쓰기. 기본 위치는 %APPDATA%\HotMacro\settings.json이고,
    /// exe 옆에 HotMacro.settings.json이 있으면 그 파일을 쓴다(휴대 모드).
    /// 쓸 때는 임시 파일에 쓴 뒤 바꿔 끼우고, 바로 전 파일을 .bak으로 남긴다.
    /// </summary>
    public sealed class SettingsStore
    {
        public const string PortableFileName = "HotMacro.settings.json";
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public SettingsStore(string filePath, bool isPortable = false)
        {
            FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
            IsPortable = isPortable;
        }

        public string FilePath { get; }
        public bool IsPortable { get; }
        public string BackupPath => FilePath + ".bak";
        public string FolderPath => Path.GetDirectoryName(FilePath);

        /// <summary>exe 위치를 보고 휴대 모드인지 정해 만든다.</summary>
        public static SettingsStore CreateDefault(string exeDirectory)
        {
            if (!string.IsNullOrEmpty(exeDirectory))
            {
                var portable = Path.Combine(exeDirectory, PortableFileName);
                if (File.Exists(portable)) return new SettingsStore(portable, true);
            }
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return new SettingsStore(Path.Combine(appData, "HotMacro", "settings.json"));
        }

        /// <summary>
        /// 설정을 읽는다. 파일이 없으면 기본 설정. 깨졌으면 깨진 파일을 옆에 보관하고
        /// .bak을 읽어 보거나 기본 설정으로 시작하며, notice에 사용자에게 알릴 말을 남긴다.
        /// </summary>
        public AppSettings Load(out string notice)
        {
            notice = null;
            if (!File.Exists(FilePath))
            {
                if (File.Exists(BackupPath) && TryRead(BackupPath, out var fromBak, out _, out _))
                {
                    notice = "설정 파일이 없어 바로 전 저장본(.bak)을 불러왔습니다.";
                    return fromBak;
                }
                return AppSettings.CreateDefault();
            }

            if (TryRead(FilePath, out var settings, out var error, out var problems))
            {
                if (settings.LoadedVersion > AppSettings.CurrentVersion)
                {
                    // 더 새 판이 만든 파일: 이 판이 모르는 값은 다음 저장 때 빠지므로 원본을 남겨 둔다.
                    string kept0 = KeepCopy("newer");
                    notice = $"더 새 판 HotMacro가 만든 설정입니다. 이 판이 모르는 값은 빠질 수 있어 원본을 {kept0} 에 남겼습니다.";
                }
                else if (problems.Count > 0)
                {
                    // 손으로 고친 파일 등에서 모양이 틀린 값은 기본값이 되고 다음 저장 때 덮이므로 원본을 남겨 둔다.
                    string kept1 = KeepCopy("partial");
                    string some = string.Join(", ", problems.Take(3)) + (problems.Count > 3 ? " 등" : "");
                    notice = $"설정 파일에서 읽지 못한 값 {problems.Count}개({some})를 기본값으로 바꿨습니다. 원본은 {kept1} 에 남겼습니다.";
                }
                return settings;
            }

            string kept = KeepCopy("broken");
            if (File.Exists(BackupPath) && TryRead(BackupPath, out var backup, out _, out _))
            {
                notice = $"설정 파일을 읽지 못해({error}) 바로 전 저장본을 불러왔습니다. 읽지 못한 파일은 {kept} 에 남겼습니다.";
                return backup;
            }
            notice = $"설정 파일을 읽지 못해({error}) 기본 설정으로 시작합니다. 읽지 못한 파일은 {kept} 에 남겼습니다.";
            return AppSettings.CreateDefault();
        }

        /// <summary>설정을 쓴다. 실패하면 IOException 등을 그대로 던진다. 잠깐 잠긴 파일을 위해 attempts번까지 해 본다.</summary>
        public void Save(AppSettings settings, int attempts = 4)
        {
            string json = SettingsSerializer.ToJson(settings);
            Directory.CreateDirectory(FolderPath);
            string tmp = FilePath + ".tmp";

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(tmp, json, Utf8NoBom);
                    if (File.Exists(FilePath))
                        File.Replace(tmp, FilePath, BackupPath, true);
                    else
                        File.Move(tmp, FilePath);
                    return;
                }
                catch (IOException) when (attempt < attempts)
                {
                    // 백신·동기화 프로그램이 잠깐 잡고 있을 수 있다.
                    Thread.Sleep(60 * attempt);
                }
                catch (UnauthorizedAccessException) when (attempt < attempts)
                {
                    Thread.Sleep(60 * attempt);
                }
            }
        }

        private static bool TryRead(string path, out AppSettings settings, out string error, out List<string> problems)
        {
            try
            {
                settings = SettingsSerializer.FromJson(File.ReadAllText(path, Encoding.UTF8), out problems);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                // 어떤 까닭이든 읽지 못하면 사용자 파일을 덮어쓰기 전에 보관하도록(Load가 KeepCopy) 실패로 돌려준다.
                settings = null;
                problems = new List<string>();
                error = ex.Message;
                return false;
            }
        }

        private string KeepCopy(string tag)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string prefix = Path.GetFileNameWithoutExtension(FilePath) + "." + tag + "-";
            string dest = Path.Combine(FolderPath, prefix + stamp + ".json");
            try
            {
                // 고치지 않은 채 다시 실행할 때마다 같은 사본이 쌓이지 않게, 내용이 같은 사본이 있으면 그것을 알려 준다.
                byte[] now = File.ReadAllBytes(FilePath);
                foreach (string old in Directory.GetFiles(FolderPath, prefix + "*.json"))
                {
                    if (new FileInfo(old).Length == now.Length && File.ReadAllBytes(old).SequenceEqual(now)) return old;
                }
                File.Copy(FilePath, dest, true);
                return dest;
            }
            catch (Exception)
            {
                return FilePath;
            }
        }
    }
}
