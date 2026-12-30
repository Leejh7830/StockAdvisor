using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace GateHelper
{
    public static class Util
    {
        public static bool IsAnyMainOperationBusy() => false;

        public static string MetaFolderOverride { get; set; }

        public static string MetaFolder
        {
            get
            {
                string folder = !string.IsNullOrWhiteSpace(MetaFolderOverride)
                    ? MetaFolderOverride
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "_meta");
                if (!Directory.Exists(folder))
                {
                    try { Directory.CreateDirectory(folder); } catch { }
                }
                return folder;
            }
        }
    }

    public static class LogManager
    {
        public enum Level
        {
            Info,
            Warning,
            Error,
            Critical,
            Debug
        }

        public static void LogMessage(string message, Level level = Level.Info, [CallerMemberName] string caller = "")
        {
            // Zero-Resource 원칙: 디스크 I/O 없이 메모리 내 무시 또는 디버그 출력만 수행
        }

        public static void LogException(Exception ex, Level level = Level.Error, string context = "", [CallerMemberName] string caller = "")
        {
        }
    }

    public static class Util_Option
    {
        public static void SaveUserOptions(AppSettings settings)
        {
            SaveUserOptions(settings, out _);
        }

        /// <summary>
        /// [Muse CU-3] 설정 저장 결과를 반환해 실패 시 UI에서 사용자에게 알릴 수 있게 한다.
        /// </summary>
        public static bool SaveUserOptions(AppSettings settings, out string error)
        {
            error = string.Empty;
            if (settings == null)
            {
                error = "저장할 옵션 객체가 비어 있습니다.";
                return false;
            }
            try
            {
                string folder = Util.MetaFolder;
                string file = Path.Combine(folder, "user_options.json");
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(settings, Newtonsoft.Json.Formatting.Indented);
                File.WriteAllText(file, json);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LogManager.LogException(ex, LogManager.Level.Warning, "Util_Option.SaveUserOptions");
                return false;
            }
        }

        public static AppSettings LoadUserOptions()
        {
            try
            {
                string file = Path.Combine(Util.MetaFolder, "user_options.json");
                if (File.Exists(file))
                {
                    string json = File.ReadAllText(file);
                    var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<AppSettings>(json);
                    if (settings != null) return settings;
                }
            }
            catch { }
            return new AppSettings();
        }
    }
}
