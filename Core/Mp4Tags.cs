using System.Buffers.Binary;
using System.Text;

namespace YeolmaeRecorder.Core;

/// <summary>
/// m4a(MP4)에 iTunes 방식 태그(encoder ©too, comment ©cmt)를 넣는다. ffprobe에서 encoder·comment로 보인다.
///
/// 윈도우 AAC 인코더(Media Foundation)는 태그를 넣는 방법이 없어서, 만든 파일의 목차(moov) 안
/// udta/meta/ilst를 직접 고쳐 쓴다. 이 인코더는 moov를 소리 데이터(mdat) 뒤에 두므로 moov 크기가
/// 바뀌어도 소리 데이터 위치(stco)는 그대로다. moov가 mdat 앞에 있는 등 예상과 다르면 손대지 않는다.
/// </summary>
public static class Mp4Tags
{
    /// <summary>태그를 넣는다. 성공하면 true. 구조가 예상과 다르면 파일을 그대로 두고 false.</summary>
    public static bool Write(string path, string encoder, string comment)
    {
        byte[] d = File.ReadAllBytes(path);
        var top = Children(d, 0, d.Length);
        if (top == null) return false;
        var moov = top.FirstOrDefault(b => b.Type == "moov");
        if (moov.Type == null) return false;
        // moov 뒤에 mdat이 있으면 소리 데이터 위치가 밀리므로 하지 않는다.
        if (top.Any(b => b.Type == "mdat" && b.Offset > moov.Offset)) return false;

        var kids = Children(d, moov.Offset + moov.Header, moov.Offset + moov.Size);
        if (kids == null) return false;

        // 새 udta: 우리 meta + 기존 udta 안의 meta 아닌 상자(예: 마이크로소프트 Xtra)
        var udtaBody = new MemoryStream();
        Write(udtaBody, BuildMeta(encoder, comment));
        var oldUdta = kids.FirstOrDefault(b => b.Type == "udta");
        if (oldUdta.Type != null)
        {
            var uk = Children(d, oldUdta.Offset + oldUdta.Header, oldUdta.Offset + oldUdta.Size);
            if (uk == null) return false;
            foreach (var b in uk.Where(b => b.Type != "meta"))
                udtaBody.Write(d, (int)b.Offset, (int)b.Size);
        }
        byte[] udta = Box("udta", udtaBody.ToArray());

        var moovBody = new MemoryStream();
        foreach (var b in kids.Where(b => b.Type != "udta"))
            moovBody.Write(d, (int)b.Offset, (int)b.Size);
        moovBody.Write(udta);
        byte[] newMoov = Box("moov", moovBody.ToArray());

        var tmp = path + ".tags";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            fs.Write(d, 0, (int)moov.Offset);
            fs.Write(newMoov);
            long after = moov.Offset + moov.Size;
            fs.Write(d, (int)after, (int)(d.Length - after));
            fs.Flush(true);
        }
        File.Move(tmp, path, overwrite: true);
        return true;
    }

    private static byte[] BuildMeta(string encoder, string comment)
    {
        // hdlr: version/flags, pre_defined, handler 'mdir', reserved 'appl' + 8바이트 0, 이름 빈 문자열
        var hdlr = new MemoryStream();
        hdlr.Write(new byte[8]);
        hdlr.Write(Encoding.ASCII.GetBytes("mdir"));
        hdlr.Write(Encoding.ASCII.GetBytes("appl"));
        hdlr.Write(new byte[8]);
        hdlr.WriteByte(0);

        var ilst = new MemoryStream();
        Write(ilst, Item("©too", encoder));
        Write(ilst, Item("©cmt", comment));

        var meta = new MemoryStream();
        meta.Write(new byte[4]); // version/flags
        Write(meta, Box("hdlr", hdlr.ToArray()));
        Write(meta, Box("ilst", ilst.ToArray()));
        return Box("meta", meta.ToArray());
    }

    private static byte[] Item(string key, string value)
    {
        var data = new MemoryStream();
        data.Write(new byte[] { 0, 0, 0, 1 }); // 형식: UTF-8 글자
        data.Write(new byte[4]);               // 언어(locale) 0
        data.Write(Encoding.UTF8.GetBytes(value));
        return Box(key, Box("data", data.ToArray()));
    }

    private static byte[] Box(string type, byte[] body)
    {
        var b = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)b.Length);
        Encoding.Latin1.GetBytes(type, 0, 4, b, 4);
        body.CopyTo(b, 8);
        return b;
    }

    private static void Write(Stream s, byte[] b) => s.Write(b, 0, b.Length);

    private readonly record struct BoxInfo(string Type, long Offset, long Size, int Header);

    /// <summary>[start, end) 안의 상자 목록. 크기가 맞지 않으면 null(손대지 않기 위해).</summary>
    private static List<BoxInfo>? Children(byte[] d, long start, long end)
    {
        var list = new List<BoxInfo>();
        long off = start;
        while (off < end)
        {
            if (end - off < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan((int)off, 4));
            string type = Encoding.Latin1.GetString(d, (int)off + 4, 4);
            int header = 8;
            if (size == 1)
            {
                if (end - off < 16) return null;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan((int)off + 8, 8));
                header = 16;
            }
            else if (size == 0) size = end - off;
            if (size < header || off + size > end) return null;
            // 64비트 크기 상자는 moov 안에서 다루지 않는다(이 인코더는 만들지 않음)
            if (header == 16 && type != "mdat") return null;
            list.Add(new BoxInfo(type, off, size, header));
            off += size;
        }
        return list;
    }
}
