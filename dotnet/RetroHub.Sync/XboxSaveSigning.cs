using System.Buffers.Binary;
using System.Numerics;

namespace RetroHub.Sync;

// hakuX's exported XboxSignatureKey is zero. Keep JSRF archives in that
// portable representation; sign only the destination copy for the real BIOS.
// Other games/layouts need their own verified rules and are never guessed.
internal static class XboxSaveSigning
{
    internal static byte[] RecodeJsrf(byte[] data, byte[] source, byte[] destination)
    {
        if (data.Length != 41088 || source.Length != 16 || destination.Length != 16)
            throw new InvalidDataException("Unsupported JSRF save layout; the original save was preserved.");
        var original = data.AsSpan(0, 20);
        byte[] target = HMACSHA1.HashData(destination, data.AsSpan(20));
        if (CryptographicOperations.FixedTimeEquals(original, target)) return data;
        if (!CryptographicOperations.FixedTimeEquals(original, HMACSHA1.HashData(source, data.AsSpan(20))))
            throw new InvalidDataException("JSRF save signature could not be verified; the original save was preserved.");
        byte[] result = (byte[])data.Clone(); target.CopyTo(result, 0); return result;
    }

    internal static void Convert(Dictionary<string, byte[]> content, string title, string game, string directory, bool toPc)
    {
        if (title != "5345000a") return;
        var saves = content.Keys.Where(p => p.StartsWith("UDATA/5345000a/", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(p).Equals("JSRFDATA.SAV", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (saves.Length == 0) return;
        string config = Path.Combine(directory, "xemu.toml");
        string Setting(string name)
        {
            foreach (string line in File.ReadLines(config))
            {
                int eq = line.IndexOf('=');
                if (eq < 0 || line[..eq].Trim() != name) continue;
                return line[(eq + 1)..].Trim().Trim('"').Replace("\\\\", "\\");
            }
            throw new IOException("JSRF save conversion needs xemu's configured BIOS and MCPX files.");
        }
        byte[] certificateKey = CertificateKey(File.ReadAllBytes(Setting("bootrom_path")), File.ReadAllBytes(Setting("flashrom_path")));
        byte[] auth = HMACSHA1.HashData(certificateKey, XboxGameSave.Certificate(game, 0xd0).AsSpan(0xc0, 16))[..16];
        foreach (string path in saves)
            content[path] = RecodeJsrf(content[path], toPc ? new byte[16] : auth, toPc ? auth : new byte[16]);
    }

    internal static byte[] CertificateKey(byte[] mcpx, byte[] flash)
    {
        if (mcpx.Length != 512 || flash.Length < 0x40000 || flash.Length > 0x400000)
            throw new InvalidDataException("Unsupported BIOS/MCPX for JSRF save conversion.");
        byte[] key = mcpx[0x1a5..0x1b5];
        byte[] bl = flash[(flash.Length - 0x6200)..(flash.Length - 0x200)];
        int[] s = Enumerable.Range(0, 256).ToArray(); int j = 0;
        for (int i = 0; i < 256; i++) { j = (j + s[i] + key[i % 16]) & 255; (s[i], s[j]) = (s[j], s[i]); }
        int x = 0; j = 0;
        for (int i = 0; i < bl.Length; i++)
        { x = (x + 1) & 255; j = (j + s[x]) & 255; (s[x], s[j]) = (s[j], s[x]); bl[i] ^= (byte)s[(s[x] + s[j]) & 255]; }
        uint[][] known = [
            [0x85f9e51a, 0xe04613d2, 0x6d86a50c, 0x77c32e3c, 0x4bd717a4],
            [0x72127625, 0x336472b9, 0xbe609bea, 0xf55e226b, 0x99958dac],
            [0x39b06e79, 0xc9bd25e8, 0xdbc6b498, 0x40b4389d, 0x86bbd7ed],
            [0x8058763a, 0xf97d4e0e, 0x865a9762, 0x8a3d920d, 0x08995b2c]];
        for (int off = 0; off <= bl.Length - 48; off++)
        {
            uint[] mid = InnerMidstate(bl.AsSpan(off, 16));
            if (known.Any(k => k.AsSpan().SequenceEqual(mid))) return bl[(off + 16)..(off + 32)];
        }
        throw new InvalidDataException("Cannot identify this BIOS's save signing key. The original save was preserved.");
    }

    static uint[] InnerMidstate(ReadOnlySpan<byte> key)
    {
        Span<byte> block = stackalloc byte[64]; block.Fill(0x36);
        for (int i = 0; i < key.Length; i++) block[i] ^= key[i];
        Span<uint> w = stackalloc uint[80];
        for (int i = 0; i < 16; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(block[(i * 4)..]);
        for (int i = 16; i < 80; i++) w[i] = BitOperations.RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
        uint a = 0x67452301, b = 0xefcdab89, c = 0x98badcfe, d = 0x10325476, e = 0xc3d2e1f0;
        unchecked
        {
            for (int i = 0; i < 80; i++)
            {
                uint f = i < 20 ? (b & c) | (~b & d) : i < 40 ? b ^ c ^ d : i < 60 ? (b & c) | (b & d) | (c & d) : b ^ c ^ d;
                uint k = i < 20 ? 0x5a827999u : i < 40 ? 0x6ed9eba1u : i < 60 ? 0x8f1bbcdcu : 0xca62c1d6u;
                uint t = BitOperations.RotateLeft(a, 5) + f + e + k + w[i];
                e = d; d = c; c = BitOperations.RotateLeft(b, 30); b = a; a = t;
            }
            return [a + 0x67452301, b + 0xefcdab89, c + 0x98badcfe, d + 0x10325476, e + 0xc3d2e1f0];
        }
    }
}
