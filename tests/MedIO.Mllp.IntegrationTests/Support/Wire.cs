using System.Text;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>Raw MLLP bytes for tests that bypass the library's framing writer.</summary>
internal static class Wire
{
    public const byte Vt = 0x0B;
    public const byte Fs = 0x1C;
    public const byte Cr = 0x0D;

    public static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    public static byte[] Frame(string payload) => Frame(Ascii(payload));

    public static byte[] Frame(byte[] payload) => [Vt, .. payload, Fs, Cr];

    public static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
