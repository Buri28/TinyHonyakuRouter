// 翻訳結果のキャッシュ。もとの Python 版の TranslationCache と同じファイル（translation_cache.sqlite3）・
// 同じ表の形・同じ数え方（キーと訳文の UTF-8 のバイト数）・同じ消し方（最後に使ってから最も長く経ったものから）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TinyHonyakuRouter.Core;

namespace TinyHonyakuRouter.Data
{
    sealed class TranslationCache
    {
        // プロセスの中で1つのロック。依頼のスレッドと画面のスレッドが同時に使っても、1つずつ開いて閉じる。
        static readonly object Lock = new object();
        static long clock;

        /// <summary>保存・消去・上限の変更で項目が増減した後に呼ぶ（どのスレッドからでも）。失敗してもキャッシュは止めない。</summary>
        public static event Action Changed;

        public string Path { get; }

        public TranslationCache(string path = null) { Path = path ?? AppEnv.CacheFile; }

        SqliteConnection Connect()
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)));
            var connection = new SqliteConnection(Path, 10000);
            try
            {
                connection.Execute(
                    "CREATE TABLE IF NOT EXISTS cache (engine TEXT, model TEXT, source TEXT, target TEXT,"
                    + " text TEXT, translation TEXT NOT NULL, size INTEGER NOT NULL, last_used INTEGER NOT NULL,"
                    + " PRIMARY KEY (engine, model, source, target, text))");
                connection.Execute("CREATE INDEX IF NOT EXISTS cache_last_used ON cache (last_used)");
            }
            catch
            {
                connection.Dispose();  // 閉じないと、壊れたファイルを消せない
                throw;
            }
            return connection;
        }

        // Python 3.12 の sqlite3 と同じ区切り方にする：読むだけの文は自動コミットで、書く処理は1つのトランザクションに。
        // 書く処理は BEGIN IMMEDIATE で始める（読んでから書きに上げると、ほかのプロセスが書いている間に待たずに
        // SQLITE_BUSY になるため。最初から書くロックを取れば busy_timeout の 10 秒まで待つ）。
        T Run<T>(Func<SqliteConnection, T> work, bool write)
        {
            lock (Lock)
            {
                using (var connection = Connect())
                {
                    if (!write) return work(connection);
                    connection.Execute("BEGIN IMMEDIATE");
                    try
                    {
                        var result = work(connection);
                        connection.Execute("COMMIT");
                        return result;
                    }
                    catch
                    {
                        try { connection.Execute("ROLLBACK"); } catch (SqliteException) { }
                        throw;
                    }
                }
            }
        }

        static void OnChanged()
        {
            var handlers = Changed;
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                try { handler(); } catch (Exception) { }
            }
        }

        /// <summary>同じ時刻に使った項目にも順が付くよう、必ず増える時刻（1970 年からのナノ秒。Python の time.time_ns と同じ尺度）。</summary>
        static long Now()
        {
            var nanoseconds = (DateTime.UtcNow.Ticks - 621355968000000000L) * 100;
            lock (Lock) return clock = Math.Max(nanoseconds, clock + 1);
        }

        const string Where = "engine=? AND model=? AND source=? AND target=? AND text=?";

        // 読むのは自動コミット、最終使用時刻の更新はそれだけで1つのトランザクション（Python 版と同じ）。
        public string Get(CacheKey key) => Run(connection =>
        {
            var hit = connection.Query("SELECT translation FROM cache WHERE " + Where, key.Values);
            if (hit.Count == 0) return null;
            connection.Execute("UPDATE cache SET last_used=? WHERE " + Where, new object[] { Now() }.Concat(key.Values).ToArray());
            return (string)hit[0][0];
        }, write: false);

        internal sealed class Entry
        {
            public readonly string Engine, Model, Source, Target, Text, Translation;
            public readonly long LastUsed;
            public readonly string StoredText;
            public bool HasSourceTerms => Text != StoredText;
            public string Direction => Source + " → " + Target;

            public Entry(object[] row)
            {
                Engine = (string)row[0];
                Model = (string)row[1];
                Source = (string)row[2];
                Target = (string)row[3];
                StoredText = (string)row[4];
                // Translator.Step は指定訳語用に目印付きの文を NUL の後に付ける。
                var separator = StoredText.IndexOf("\0source-terms-v1\0", StringComparison.Ordinal);
                Text = separator < 0 ? StoredText : StoredText.Substring(0, separator);
                Translation = (string)row[5];
                LastUsed = (long)row[6];
            }
        }

        public const int PageSize = 50;

        public (string[] Languages, string[] Engines) Filters() => Run(db => (
            db.Query("SELECT source FROM cache UNION SELECT target FROM cache ORDER BY 1").Select(r => (string)r[0]).ToArray(),
            db.Query("SELECT DISTINCT engine FROM cache ORDER BY engine").Select(r => (string)r[0]).ToArray()
        ), write: false);

        // Get と違い、閲覧では LRU の順序を変えない。件数とページは同じ時点で読む。
        public (long Count, long Offset, Entry[] Rows) Browse(string search, string language, string engine, long offset)
            => Run(db =>
        {
            var conditions = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(search))
            {
                // SQLite の length(TEXT) は最初の NUL まで。内部キーを検索しない。
                conditions.Add("(instr(lower(substr(text,1,length(text))),lower(?)) OR instr(lower(translation),lower(?)))");
                args.Add(search);
                args.Add(search);
            }
            if (language != null)
            {
                conditions.Add("(source=? OR target=?)");
                args.Add(language);
                args.Add(language);
            }
            if (engine != null)
            {
                conditions.Add("engine=?");
                args.Add(engine);
            }
            var where = conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);
            db.Execute("BEGIN");
            var count = (long)db.Scalar("SELECT count(*) FROM cache" + where, args.ToArray());
            offset = Math.Min(offset, Math.Max(0, count - 1) / PageSize * PageSize);
            args.Add(PageSize);
            args.Add(offset);
            var rows = db.Query("SELECT engine,model,source,target,text,translation,last_used FROM cache" + where
                + " ORDER BY last_used DESC,rowid DESC LIMIT ? OFFSET ?", args.ToArray());
            db.Execute("COMMIT");
            return (count, offset, rows.Select(r => new Entry(r)).ToArray());
        }, write: false);

        public void Delete(Entry entry)
        {
            // 確認中に同じキーの訳文が置き換わった場合は残す。
            if (Run(db =>
            {
                db.Execute("DELETE FROM cache WHERE " + Where + " AND translation=?",
                    entry.Engine, entry.Model, entry.Source, entry.Target, entry.StoredText, entry.Translation);
                return (long)db.Scalar("SELECT changes()") > 0;
            }, write: true)) OnChanged();
        }

        public void Put(CacheKey key, string translation, long maxBytes)
        {
            var size = key.Values.Concat(new object[] { translation }).Sum(value => (long)Encoding.UTF8.GetByteCount((string)value));
            if (size > maxBytes) return;
            Run(connection =>
            {
                connection.Execute("INSERT OR REPLACE INTO cache VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                                   key.Values.Concat(new object[] { translation, size, Now() }).ToArray());
                return Evict(connection, maxBytes);
            }, write: true);
            OnChanged();
        }

        public void Trim(long maxBytes)
        {
            if (Run(connection => Evict(connection, maxBytes), write: true)) OnChanged();
        }

        static bool Evict(SqliteConnection connection, long maxBytes)
        {
            var total = (long)connection.Scalar("SELECT COALESCE(SUM(size), 0) FROM cache");
            if (total <= maxBytes) return false;
            var doomed = new List<long>();
            foreach (var row in connection.Query("SELECT rowid, size FROM cache ORDER BY last_used"))
            {
                if (total <= maxBytes) break;
                doomed.Add((long)row[0]);
                total -= (long)row[1];
            }
            foreach (var rowid in doomed) connection.Execute("DELETE FROM cache WHERE rowid=?", rowid);
            return doomed.Count > 0;
        }

        /// <summary>全部消す。壊れたファイルで消せないときは、ファイルごと消して次に使うときに作り直す。</summary>
        public void Clear()
        {
            try
            {
                Run(connection => { connection.Execute("DELETE FROM cache"); return true; }, write: true);
                lock (Lock)
                {
                    using (var connection = new SqliteConnection(Path, 10000)) connection.Execute("VACUUM");
                }
            }
            catch (SqliteException)
            {
                lock (Lock)
                {
                    foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
                    {
                        try { File.Delete(Path + suffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
            finally
            {
                OnChanged();
            }
        }

        /// <summary>(保存しているバイト数, 件数)</summary>
        public (long Bytes, long Count) Usage() => Run(connection =>
        {
            var row = connection.Query("SELECT COALESCE(SUM(size), 0), COUNT(*) FROM cache")[0];
            return ((long)row[0], (long)row[1]);
        }, write: false);

        /// <summary>cache_fill：上限に対する使用量（バーの値 0〜1000、割合）。どちらも 0.1% 単位で切り捨て。バーは満杯で止め、割合は 100 を超えてもそのまま。</summary>
        public static (int Bar, double Percent) Fill(long usedBytes, int maxMb)
        {
            var limit = (long)Math.Max(maxMb, 1) << 20;
            var permille = Math.Max(usedBytes, 0) * 1000 / limit;
            return ((int)Math.Min(1000, permille), permille / 10.0);
        }

        /// <summary>format_cache_size：「0 KB」「12.5 KB」「12.3 MB」（GB は使わない）。</summary>
        public static string FormatSize(long size)
        {
            if (size <= 0) return "0 KB";
            // size / 1024 と size / 1048576 は 10 進でも割り切れるので decimal で正確に持ち、Python の round と
            // f"{x:.1f}" と同じく偶数への丸めにする（1 MB の少し手前が「1024.0 KB」にならないように）。
            var kb = Math.Round(size / 1024m, 1, MidpointRounding.ToEven);
            if (kb < 1024) return kb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " KB";
            return Math.Round(size / 1048576m, 1, MidpointRounding.ToEven)
                .ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }
    }

    /// <summary>キャッシュのキー（エンジン, モデル, 翻訳元, 翻訳先, 原文）。</summary>
    sealed class CacheKey
    {
        public CacheKey(string engine, string model, string source, string target, string text)
        {
            Values = new object[] { engine, model, source, target, text };
        }

        public object[] Values { get; }
    }
}
