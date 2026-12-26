using System.Text;

namespace Ghostbar.Tools;

/// <summary>Text of a file with its encoding, so that saving a change leaves the rest of the file as it was.</summary>
public record TextFile(string Text, Encoding Encoding)
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    public static readonly Encoding Utf8 = new UTF8Encoding(false);

    // Older Windows programs save umlauts like this. Unlike UTF-8 every byte is valid, so nothing gets lost.
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(
        1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public static TextFile Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        try
        {
            var start = bom ? Encoding.UTF8.Preamble.Length : 0;
            return new TextFile(StrictUtf8.GetString(bytes, start, bytes.Length - start), new UTF8Encoding(bom));
        }
        catch (DecoderFallbackException)
        {
            return new TextFile(Windows1252.GetString(bytes), Windows1252);
        }
    }

    public static void Write(string path, string text, Encoding encoding)
    {
        byte[] bytes;
        try
        {
            bytes = [.. encoding.Preamble, .. encoding.GetBytes(text)];
        }
        catch (EncoderFallbackException)
        {
            throw new ToolException("the file is saved as Windows-1252, which has no character for a part of the new text. Use only Western European characters.");
        }
        File.WriteAllBytes(path, bytes);
    }
}
