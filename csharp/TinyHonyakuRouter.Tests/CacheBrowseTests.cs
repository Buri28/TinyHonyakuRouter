using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        public static void CacheBrowseSourceTerms()
        {
            using (new GuiScope())
            {
                var cache = new TranslationCache();
                cache.Put(new CacheKey("test", "one", "en", "ja", "Hello world\0source-terms-v1\0Hello __THR0__"),
                    "こんにちは __THR0__", 10000);
                var row = cache.Browse("WORLD", null, null, 0).Rows.Single();
                Check.True(row.HasSourceTerms, "dictionary marker");
                Check.Equal("Hello world", row.Text, "visible source");
                Check.Equal(0L, cache.Browse("source-terms-v1", null, null, 0).Count, "hidden suffix");
                cache.Delete(row);
                Check.Equal(0L, cache.Usage().Count, "delete by full key");
            }
        }

        public static void CacheBrowseAndApply()
        {
            using (var scope = new GuiScope())
            {
                var cache = new TranslationCache();
                Check.Equal(0L, cache.Browse("", null, null, 0).Count, "empty");
                var text = string.Join("\n", Enumerable.Repeat("Hello %_", 200));
                var result = string.Join("\n", Enumerable.Repeat("こんにちは", 200));
                var key = new CacheKey("test", "two", "en", "ja", text);
                cache.Put(new CacheKey("test", "one", "en", "ja", text), "別訳", 100000);
                cache.Put(new CacheKey("other", "one", "de", "en", "Hallo"), "Hello", 100000);
                cache.Put(key, result, 100000);
                var before = cache.Browse("", null, null, 0).Rows;
                Check.Equal("two", before[0].Model, "latest");
                Check.Equal(2L, cache.Browse("%_", "ja", "test", 0).Count, "literal search");
                var window = Window(scope);
                window.Completed(window.Generation, "/engines", new JsonObject { ["engines"] = new JsonObject
                {
                    ["builtin"] = new List<object> { new JsonObject { ["available"] = true,
                        ["model"] = "current", ["pairs"] = new List<object> { new List<object> { "ja", "en" } } } }
                } }, "");
                JsonObject sent = null;
                window.SendRequest = (path, payload) => sent = payload;
                using (var dialog = new CacheDialog())
                {
                    Exception failure = null;
                    dialog.Shown += (sender, args) => dialog.BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            Pump(() => dialog.Grid.RowCount == 3 && dialog.Original.ScrollBars == ScrollBars.Vertical);
                            dialog.Grid.CurrentCell = dialog.Grid[0, 1];
                            Pump(() => dialog.Original.Text == "Hallo");
                            dialog.Language.SelectedItem = "en";
                            dialog.Engine.SelectedItem = "test";
                            Pump(() => dialog.Grid.RowCount == 2);
                            dialog.Search.Text = "nothing";
                            dialog.Search.Text = "にち";
                            Pump(() => dialog.Grid.RowCount == 1);
                            Check.True(dialog.CopyOriginal.Enabled && dialog.CopyOriginal.Visible, "copy available");
                            dialog.CopyOriginal.PerformClick();
                            dialog.CopyResult.PerformClick();
                            Check.Equal(2, scope.Copied.Count, "copies");
                            Check.Equal(text, scope.Copied[0].Replace("\r", ""), "copy source");
                            Check.Equal(result, scope.Copied[1].Replace("\r", ""), "copy result");
                            typeof(DataGridView).GetMethod("OnCellDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic)
                                .Invoke(dialog.Grid, new object[] { new DataGridViewCellEventArgs(2, 0) });
                            Check.True(dialog.Chosen != null, "double-click");
                        }
                        catch (Exception error) { failure = error; dialog.Close(); }
                    }));
                    var action = dialog.ShowDialog();
                    if (failure != null) throw failure;
                    Check.Equal(DialogResult.OK, action, "apply");
                    window.ApplyCache(dialog.Chosen);
                }
                Check.True(sent == null, "no automatic request");
                Check.Equal(result, window.Output.Text.Replace("\r", ""), "output");
                Check.True(before.Select(x => x.LastUsed).SequenceEqual(cache.Browse("", null, null, 0).Rows.Select(x => x.LastUsed)), "LRU unchanged");
                window.Submit();
                Check.Equal(text, sent["text"], "source");
                Check.Equal("en", sent["source"], "from");
                Check.Equal("ja", sent["target"], "to");
                Check.Equal("builtin", sent["engine"], "engine");
                Check.Equal("current", sent["model"], "model");
                cache.Delete(before[0]);
                Check.Equal("one", cache.Browse("", "ja", null, 0).Rows.Single().Model, "other model retained");
                cache.Put(key, "replacement", 100000);
                cache.Delete(before[0]);
                Check.Equal(3L, cache.Usage().Count, "replacement retained");
                cache.Clear();
                Check.Equal(0L, cache.Usage().Count, "clear");
            }
        }
    }
}
