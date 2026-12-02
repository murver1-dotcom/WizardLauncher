#r "System.Drawing.dll"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

var srcPath = args[0];
var icoPath = args[1];
var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
using (var src = Image.FromFile(srcPath))
{
    var images = new List<Bitmap>();
    var payloads = new List<byte[]>();
    foreach (var s in sizes)
    {
        var bmp = new Bitmap(s, s);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, s, s);
        }
        images.Add(bmp);
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            payloads.Add(ms.ToArray());
        }
    }
    using (var fs = new FileStream(icoPath, FileMode.Create))
    using (var bw = new BinaryWriter(fs))
    {
        bw.Write((short)0);
        bw.Write((short)1);
        bw.Write((short)images.Count);
        var offset = 6 + 16 * images.Count;
        for (var i = 0; i < images.Count; i++)
        {
            var bmp = images[i];
            var png = payloads[i];
            bw.Write((byte)(bmp.Width >= 256 ? 0 : bmp.Width));
            bw.Write((byte)(bmp.Height >= 256 ? 0 : bmp.Height));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((short)1);
            bw.Write((short)32);
            bw.Write(png.Length);
            bw.Write(offset);
            offset += png.Length;
        }
        foreach (var p in payloads) bw.Write(p);
    }
    foreach (var b in images) b.Dispose();
}
Console.WriteLine(icoPath);
