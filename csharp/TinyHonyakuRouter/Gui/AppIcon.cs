// ウィンドウ・タスクバー・トレイのアイコン。Python 版の make_icon・draw_icon と同じ絵柄（紺〜青の丸角に白抜きの
// 「A ⇄ あ」）を、画像ファイルを持たずに起動時に描く。大きさ 16・24・32・48・64・256。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;

namespace TinyHonyakuRouter.Gui
{
    static class AppIcon
    {
        public static readonly int[] Sizes = { 16, 24, 32, 48, 64, 256 };
        static readonly string[] Fonts = { "Yu Gothic UI", "Meiryo UI", "Meiryo", "MS UI Gothic" };
        static readonly Color Navy = ColorTranslator.FromHtml("#1b2f73");
        static readonly Color Blue = ColorTranslator.FromHtml("#2f7de1");
        static Icon icon;

        /// <summary>全部の大きさを入れたアイコン（1回だけ作る）。</summary>
        public static Icon Icon => icon ?? (icon = Make());

        public static FontFamily IconFont()
        {
            using (var installed = new InstalledFontCollection())
            {
                var names = new HashSet<string>(installed.Families.Select(f => f.Name));
                foreach (var name in Fonts)
                    if (names.Contains(name)) return new FontFamily(name);
            }
            return FontFamily.GenericSansSerif;
        }

        static GraphicsPath Rounded(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            var d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>文字の形（パス）を、インクの外接矩形が box に収まるように拡大して塗る（中央はインクの中心）。</summary>
        static void Glyph(Graphics g, FontFamily family, string text, RectangleF box)
        {
            using (var path = new GraphicsPath())
            {
                var style = family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                path.AddString(text, family, (int)style, 100, PointF.Empty, StringFormat.GenericTypographic);
                var ink = path.GetBounds();
                if (ink.Width <= 0 || ink.Height <= 0) return;
                var scale = Math.Min(box.Width / ink.Width, box.Height / ink.Height);
                using (var matrix = new Matrix())
                {
                    matrix.Translate(box.X + box.Width / 2, box.Y + box.Height / 2);
                    matrix.Scale(scale, scale);
                    matrix.Translate(-(ink.X + ink.Width / 2), -(ink.Y + ink.Height / 2));
                    path.Transform(matrix);
                }
                g.FillPath(Brushes.White, path);
            }
        }

        static void Arrow(Graphics g, PointF start, PointF end, float head, float width)
        {
            using (var pen = new Pen(Color.White, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(pen, start, end);
                var d = end.X > start.X ? head : -head;
                g.DrawLines(pen, new[] { new PointF(end.X - d, end.Y - head), end, new PointF(end.X - d, end.Y + head) });
            }
        }

        /// <summary>1つの大きさの絵（Python 版の draw_icon と同じ配置）。</summary>
        public static Bitmap Draw(int size)
        {
            var image = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(image))
            using (var family = IconFont())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size;
                using (var gradient = new LinearGradientBrush(new PointF(0, 0), new PointF(s, s), Navy, Blue))
                using (var square = Rounded(new RectangleF(0, 0, s, s), s * 0.2f))
                    g.FillPath(gradient, square);
                if (size < 32)
                {
                    // ⇄ を間に置くには小さい：A と あ を並べ、下に ↔ を1つ。
                    Glyph(g, family, "A", new RectangleF(s * 0.06f, s * 0.1f, s * 0.36f, s * 0.56f));
                    Glyph(g, family, "あ", new RectangleF(s * 0.47f, s * 0.08f, s * 0.48f, s * 0.6f));
                    float y = s * 0.83f, head = Math.Max(2f, s * 0.1f), width = Math.Max(1.5f, s * 0.08f);
                    Arrow(g, new PointF(s * 0.5f, y), new PointF(s * 0.84f, y), head, width);
                    Arrow(g, new PointF(s * 0.5f, y), new PointF(s * 0.16f, y), head, width);
                }
                else
                {
                    Glyph(g, family, "A", new RectangleF(s * 0.07f, s * 0.28f, s * 0.29f, s * 0.44f));
                    Glyph(g, family, "あ", new RectangleF(s * 0.59f, s * 0.27f, s * 0.35f, s * 0.46f));
                    float x0 = s * 0.39f, x1 = s * 0.56f, head = s * 0.055f, width = Math.Max(1.5f, s * 0.045f);
                    Arrow(g, new PointF(x0, s * 0.43f), new PointF(x1, s * 0.43f), head, width);
                    Arrow(g, new PointF(x1, s * 0.57f), new PointF(x0, s * 0.57f), head, width);
                }
            }
            return image;
        }

        /// <summary>全部の大きさを PNG で入れた .ico を作って読む（Windows Vista 以降は PNG の入ったアイコンを読める）。</summary>
        public static Icon Make()
        {
            using (var stream = new MemoryStream())
            {
                var images = Sizes.Select(size =>
                {
                    using (var bitmap = Draw(size))
                    using (var png = new MemoryStream())
                    {
                        bitmap.Save(png, ImageFormat.Png);
                        return png.ToArray();
                    }
                }).ToList();
                var writer = new BinaryWriter(stream);
                writer.Write((short)0);
                writer.Write((short)1);
                writer.Write((short)images.Count);
                var offset = 6 + 16 * images.Count;
                for (var i = 0; i < images.Count; i++)
                {
                    var size = Sizes[i];
                    writer.Write((byte)(size >= 256 ? 0 : size));
                    writer.Write((byte)(size >= 256 ? 0 : size));
                    writer.Write((byte)0);
                    writer.Write((byte)0);
                    writer.Write((short)1);
                    writer.Write((short)32);
                    writer.Write(images[i].Length);
                    writer.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var image in images) writer.Write(image);
                writer.Flush();
                stream.Position = 0;
                return new Icon(stream);
            }
        }

        /// <summary>トレイなど決まった大きさで使うアイコン（.ico から近い大きさを選ばせる）。</summary>
        public static Icon Sized(int size) => new Icon(Icon, size, size);
    }
}
