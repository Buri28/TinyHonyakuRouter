using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    static partial class OpusRuntime
    {
        public const string LibraryName = "OpusMtNative.dll";
        public const string Version = "1";
        public static string Folder => Path.Combine(AppEnv.SettingsDir, "addons", "opus-mt", Version);
        public static string LibraryPath => Path.Combine(Folder, LibraryName);
        public static bool Installed => Matches(LibraryPath, LibrarySize, LibraryHash);

        static readonly ConcurrentDictionary<string, (DateTime Modified, DateTime Created, long Size, string Hash)> Hashes =
            new ConcurrentDictionary<string, (DateTime, DateTime, long, string)>(StringComparer.OrdinalIgnoreCase);

        public static bool Matches(string path, long size, string hash)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != size || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    return false;
                if (!Hashes.TryGetValue(path, out var entry) || entry.Modified != info.LastWriteTimeUtc ||
                    entry.Created != info.CreationTimeUtc || entry.Size != size)
                {
                    entry = (info.LastWriteTimeUtc, info.CreationTimeUtc, size, ModelDownload.Sha256(path));
                    Hashes[path] = entry;
                }
                return entry.Hash == hash;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static bool ModelReady(OpusModels model) =>
            model.Files.All(f => Matches(Path.Combine(AppEnv.OpusFolder(model.Name), f.Name), f.Size, f.Hash));

        public static string Problem(OpusModels model)
        {
            if (!Installed) return Engines.Ct2AddonMissing;
            return ModelReady(model) ? null : Engines.Ct2ModelMissing;
        }

        static readonly Regex Breaks = new Regex("\\r\\n|[\\r\\n\\v\\f\\x1c-\\x1e\\x85\\u2028\\u2029]");
        const string Japanese = "\\u3000-\\u30ff\\u3400-\\u4dbf\\u4e00-\\u9fff\\uf900-\\ufaff\\uff01-\\uff9f\\uffe0-\\uffe6";
        static readonly Regex JapaneseSpaces = new Regex($"(?<=[{Japanese}])[ \\t]+(?=[{Japanese}.,!?;:)\\]])");

        public static string Translate(OpusModels model, string text)
        {
            var folder = Path.GetFullPath(AppEnv.OpusFolder(model.Name));
            var config = (JsonObject)Json.Parse(File.ReadAllText(Path.Combine(folder, "config.json")));
            var appendEos = Equals(config.Get("add_source_eos"), true) ? 0 : 1;
            var lines = Breaks.Split(text);
            if (lines.Length > 1 && lines[lines.Length - 1].Length == 0)
                Array.Resize(ref lines, lines.Length - 1);

            // Search the versioned add-on directory and System32 for the native dependencies.
            var library = LoadLibraryEx(Path.GetFullPath(LibraryPath), IntPtr.Zero, 0x100 | 0x800);
            if (library == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var open = Import<OpenModel>(library, "opus_open");
                var run = Import<TranslateLine>(library, "opus_translate");
                var close = Import<Release>(library, "opus_close");
                var free = Import<Release>(library, "opus_free");
                var sharedVocabulary = model.Files.Any(f => f.Name == "shared_vocabulary.json") ? 1 : 0;
                var handle = open(folder, appendEos, sharedVocabulary, out var error);
                if (handle == IntPtr.Zero) throw new InvalidOperationException(Read(error, free));
                try
                {
                    for (var i = 0; i < lines.Length; i++)
                    {
                        var input = Encoding.UTF8.GetBytes(lines[i] + "\0");
                        var code = run(handle, input, (UIntPtr)(input.Length - 1), out var value);
                        var line = Read(value, free);
                        if (code != 0) throw new InvalidOperationException(line);
                        lines[i] = line;
                    }
                }
                finally
                {
                    close(handle);
                }
            }
            finally
            {
                FreeLibrary(library);
            }
            var result = Py.Strip(string.Join("\n", lines));
            return model.Target == "ja" ? JapaneseSpaces.Replace(result, "") : result;
        }

        static T Import<T>(IntPtr library, string name) where T : Delegate
        {
            var address = GetProcAddress(library, name);
            if (address == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        static string Read(IntPtr value, Release free)
        {
            if (value == IntPtr.Zero) throw new OutOfMemoryException();
            try
            {
                var size = 0;
                while (Marshal.ReadByte(value, size) != 0) ++size;
                var bytes = new byte[size];
                Marshal.Copy(value, bytes, 0, size);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                free(value);
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate IntPtr OpenModel([MarshalAs(UnmanagedType.LPUTF8Str)] string folder, int appendEos,
            int sharedVocabulary, out IntPtr error);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int TranslateLine(IntPtr model, byte[] text, UIntPtr length, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void Release(IntPtr value);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr library, string name);
        [DllImport("kernel32.dll")]
        static extern bool FreeLibrary(IntPtr library);
    }
}
