using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

// 生成 app.ico：红色粗箭头（右向，表示推流），含 256/64/48/32/16 多尺寸（PNG 内嵌格式）
internal static class MakeIcon
{
    private static int Main()
    {
        try
        {
            int[] sizes = { 256, 64, 48, 32, 16 };
            var entries = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
                entries[i] = Render(sizes[i]);

            using (var fs = new FileStream("app.ico", FileMode.Create))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write((ushort)0); // reserved
                bw.Write((ushort)1); // type: icon
                bw.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    int s = sizes[i];
                    bw.Write((byte)(s >= 256 ? 0 : s)); // width (0 = 256)
                    bw.Write((byte)(s >= 256 ? 0 : s)); // height
                    bw.Write((byte)0); // palette
                    bw.Write((byte)0); // reserved
                    bw.Write((ushort)1); // planes
                    bw.Write((ushort)32); // bpp
                    bw.Write((uint)entries[i].Length);
                    bw.Write((uint)offset);
                    offset += entries[i].Length;
                }
                for (int i = 0; i < sizes.Length; i++)
                    bw.Write(entries[i]);
            }
            Console.WriteLine("app.ico 已生成 (" + new FileInfo("app.ico").Length + " bytes)");
            File.WriteAllBytes("preview.png", Render(256));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("失败: " + ex.Message);
            return 1;
        }
    }

    private static byte[] Render(int size)
    {
        using (var ms = new MemoryStream())
        {
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                float s = size / 256f;
                Color red = Color.FromArgb(255, 229, 57, 53); // #E53935

                // 粗箭头（右向），256 坐标系
                PointF[] pts = new PointF[]
                {
                    new PointF(28 * s, 88 * s),   // 尾部左上
                    new PointF(140 * s, 88 * s),  // 尾部右上
                    new PointF(140 * s, 36 * s),  // 头部上沿
                    new PointF(232 * s, 128 * s), // 箭尖
                    new PointF(140 * s, 220 * s), // 头部下沿
                    new PointF(140 * s, 168 * s), // 尾部右下
                    new PointF(28 * s, 168 * s),  // 尾部左下
                };
                using (var brush = new SolidBrush(red))
                    g.FillPolygon(brush, pts);

                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            }
            return ms.ToArray();
        }
    }
}
