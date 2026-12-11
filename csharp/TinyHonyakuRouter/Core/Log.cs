// 起動・待ち受け・builtin の失敗を残すログ（DataDir\TinyHonyakuRouter.log。1 MB を超えたら .old に回す）。
using System;
using System.Linq;
using System.IO;
using System.Text;

namespace TinyHonyakuRouter.Core
{
    static class Log
    {
        static readonly object Lock = new object();

        public static string FilePath => Path.Combine(AppEnv.DataDir, "TinyHonyakuRouter.log");

        /// <summary>ログに書く例外の文。AggregateException（Task.Wait など）は中の例外の文を並べる（「1 つ以上のエラーが発生しました」だけにしない）。</summary>
        public static string Describe(Exception error)
        {
            if (error is AggregateException aggregate)
                return string.Join(" / ", aggregate.Flatten().InnerExceptions.Select(inner => inner.GetType().Name + ": " + inner.Message));
            return error.Message;
        }

        public static void Write(string message)
        {
            lock (Lock)
            {
                try
                {
                    Directory.CreateDirectory(AppEnv.DataDir);
                    var file = new FileInfo(FilePath);
                    if (file.Exists && file.Length > 1 << 20)
                    {
                        File.Delete(FilePath + ".old");
                        File.Move(FilePath, FilePath + ".old");
                    }
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{System.Diagnostics.Process.GetCurrentProcess().Id}] {message}\r\n",
                                       new UTF8Encoding(false));
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            }
        }
    }
}
