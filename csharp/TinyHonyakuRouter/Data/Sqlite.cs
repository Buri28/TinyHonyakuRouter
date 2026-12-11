// Windows 10 以降に入っている %SystemRoot%\System32\winsqlite3.dll を P/Invoke で呼ぶ（SQLite を同梱しない）。
// 文字列は Python の sqlite3 と同じく UTF-8 で、長さを付けて渡す（NUL を含む文字列もそのまま保存・照合できる）。
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyHonyakuRouter.Data
{
    sealed class SqliteException : Exception
    {
        public SqliteException(int code, string message) : base(message) { Code = code; }
        public int Code { get; }
    }

    sealed class SqliteConnection : IDisposable
    {
        const string Dll = "winsqlite3.dll";
        const int Ok = 0, Row = 100, Done = 101;
        const int OpenReadWrite = 0x2, OpenCreate = 0x4, OpenFullMutex = 0x10000;
        static readonly IntPtr Transient = new IntPtr(-1);
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        IntPtr db;

        public SqliteConnection(string path, int busyTimeoutMs)
        {
            var code = sqlite3_open_v2(Utf8z(path), out db, OpenReadWrite | OpenCreate | OpenFullMutex, IntPtr.Zero);
            if (code != Ok)
            {
                var message = db != IntPtr.Zero ? ErrorMessage() : "unable to open database file";
                Dispose();
                throw new SqliteException(code, message);
            }
            sqlite3_busy_timeout(db, busyTimeoutMs);
        }

        static byte[] Utf8z(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Array.Resize(ref bytes, bytes.Length + 1);
            return bytes;
        }

        string ErrorMessage() => Marshal.PtrToStringUni(sqlite3_errmsg16(db)) ?? "unknown error";

        /// <summary>SQL を1文実行し、結果の行（列は string・long・null）を返す。</summary>
        public List<object[]> Query(string sql, params object[] args)
        {
            var bytes = Utf8z(sql);
            var code = sqlite3_prepare_v2(db, bytes, bytes.Length, out var statement, IntPtr.Zero);
            if (code != Ok) throw new SqliteException(code, ErrorMessage());
            try
            {
                for (var i = 0; i < args.Length; i++) Bind(statement, i + 1, args[i]);
                var rows = new List<object[]>();
                while (true)
                {
                    code = sqlite3_step(statement);
                    if (code == Done) return rows;
                    if (code != Row) throw new SqliteException(code, ErrorMessage());
                    var columns = sqlite3_column_count(statement);
                    var row = new object[columns];
                    for (var c = 0; c < columns; c++) row[c] = Column(statement, c);
                    rows.Add(row);
                }
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }

        public void Execute(string sql, params object[] args) => Query(sql, args);

        public object Scalar(string sql, params object[] args)
        {
            var rows = Query(sql, args);
            return rows.Count > 0 ? rows[0][0] : null;
        }

        void Bind(IntPtr statement, int index, object value)
        {
            int code;
            switch (value)
            {
                case null: code = sqlite3_bind_null(statement, index); break;
                case string text:
                    var bytes = Encoding.UTF8.GetBytes(text);
                    code = sqlite3_bind_text(statement, index, bytes, bytes.Length, Transient);
                    break;
                case long number: code = sqlite3_bind_int64(statement, index, number); break;
                case int number: code = sqlite3_bind_int64(statement, index, number); break;
                default: throw new ArgumentException("Unsupported parameter " + value.GetType());
            }
            if (code != Ok) throw new SqliteException(code, ErrorMessage());
        }

        static object Column(IntPtr statement, int index)
        {
            switch (sqlite3_column_type(statement, index))
            {
                case 1: return sqlite3_column_int64(statement, index);  // INTEGER
                case 5: return null;  // NULL
                default:
                    var pointer = sqlite3_column_text(statement, index);
                    var length = sqlite3_column_bytes(statement, index);
                    var bytes = new byte[length];
                    if (length > 0) Marshal.Copy(pointer, bytes, 0, length);
                    try { return StrictUtf8.GetString(bytes); }
                    catch (DecoderFallbackException) { throw new SqliteException(1, "Could not decode to UTF-8"); }
            }
        }

        public void Dispose()
        {
            if (db != IntPtr.Zero) { sqlite3_close_v2(db); db = IntPtr.Zero; }
        }

        /// <summary>winsqlite3.dll を呼べるか（Windows 10 より前では無い）。</summary>
        public static bool Available()
        {
            try { return sqlite3_libversion_number() > 0; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_libversion_number();
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_step(IntPtr statement);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_finalize(IntPtr statement);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_bind_text(IntPtr statement, int index, byte[] text, int bytes, IntPtr destructor);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_bind_null(IntPtr statement, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_column_count(IntPtr statement);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_column_type(IntPtr statement, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern long sqlite3_column_int64(IntPtr statement, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_column_text(IntPtr statement, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_column_bytes(IntPtr statement, int index);
    }
}
