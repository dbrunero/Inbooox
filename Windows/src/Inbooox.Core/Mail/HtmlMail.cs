using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Inbooox.Core;

/// <summary>Conversioni tra testo semplice e HTML per firme e messaggi, e gestione delle immagini incorporate.
/// Stesso comportamento della versione Mac (HTMLMail.swift).</summary>
public static partial class HtmlMail
{
    /// <summary>Prefisso dei segnaposto che negli editor sostituiscono le immagini (i data: sarebbero lunghissimi da mostrare).</summary>
    public const string TokenPrefix = "inbooox-img:";
    /// <summary>Dimensione massima di un'immagine da incorporare in una firma o in un messaggio.</summary>
    public const int MaxImageBytes = 1_500_000;

    /// <summary>Testo semplice → HTML, carattere per carattere: Escape(a + b) == Escape(a) + Escape(b).</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\n': sb.Append("<br>\n"); break;
                case '\r': break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }

    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Singleline;
    [GeneratedRegex(@"<(head|style|script|title)\b[^>]*>.*?</\1\s*>", Opt)] private static partial Regex DropBlocks();
    [GeneratedRegex(@"<br\s*/?>[ \t]*(\r?\n)?", Opt)] private static partial Regex LineBreak();
    [GeneratedRegex(@"<img\b[^>]*>", Opt)] private static partial Regex Image();
    [GeneratedRegex("\\balt\\s*=\\s*(\"([^\"]*)\"|'([^']*)')", Opt)] private static partial Regex AltAttr();
    [GeneratedRegex(@"</(p|div|h[1-6]|li|tr|table|blockquote|ul|ol)\s*>", Opt)] private static partial Regex BlockEnd();
    [GeneratedRegex(@"<li\b[^>]*>", Opt)] private static partial Regex ListItem();
    [GeneratedRegex(@"<!--.*?-->|<[^>]+>", Opt)] private static partial Regex AnyTag();
    [GeneratedRegex(@"[ \t]*\r?\n[ \t]*", Opt)] private static partial Regex RawNewline();
    [GeneratedRegex(@"&(#x[0-9a-f]+|#[0-9]+|[a-z]+);", Opt)] private static partial Regex Entity();
    [GeneratedRegex("\n{3,}")] private static partial Regex ManyBreaks();
    [GeneratedRegex(@"data:(image/[a-z0-9.+-]+);base64,([a-z0-9+/=\s]+)", Opt)] private static partial Regex DataUri();

    /// <summary>HTML → testo semplice. Inverte Escape: ToPlain(Escape(x)) == x.</summary>
    public static string ToPlain(string html)
    {
        const string nl = "\u0001";
        var s = DropBlocks().Replace(html, "");
        s = LineBreak().Replace(s, nl);
        // Le immagini diventano il loro testo alternativo.
        s = Image().Replace(s, m =>
        {
            var a = AltAttr().Match(m.Value);
            var value = a.Success ? (a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Value).Trim() : "";
            return (value.Length > 0 ? value : "[immagine]").Replace("<", "&lt;");
        });
        s = BlockEnd().Replace(s, nl);
        s = ListItem().Replace(s, "• ");
        s = AnyTag().Replace(s, "");
        s = RawNewline().Replace(s, " ");
        s = DecodeEntities(s).Replace(nl, "\n");
        return ManyBreaks().Replace(s, "\n\n");
    }

    private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"", ["apos"] = "'", ["nbsp"] = " ", ["euro"] = "€", ["copy"] = "©", ["reg"] = "®",
        ["egrave"] = "è", ["eacute"] = "é", ["agrave"] = "à", ["igrave"] = "ì", ["ograve"] = "ò", ["ugrave"] = "ù", ["hellip"] = "…", ["mdash"] = "—", ["ndash"] = "–",
    };

    public static string DecodeEntities(string s) => Entity().Replace(s, m =>
    {
        var name = m.Groups[1].Value;
        try
        {
            if (name.StartsWith("#x", StringComparison.OrdinalIgnoreCase))
                return char.ConvertFromUtf32(int.Parse(name[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)).Replace('\u00A0', ' ');
            if (name.StartsWith('#'))
                return char.ConvertFromUtf32(int.Parse(name[1..], CultureInfo.InvariantCulture)).Replace('\u00A0', ' ');
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException) { return m.Value; }
        return Named.TryGetValue(name, out var v) ? v : m.Value;
    });

    // MARK: Immagini

    public static string DataUriOf(byte[] data, string mimeType) => $"data:{mimeType};base64,{Convert.ToBase64String(data)}";

    /// <summary>Il segnaposto di un'immagine: dipende solo dal contenuto, così la stessa immagine ha sempre lo stesso.</summary>
    public static string TokenFor(string dataUri) =>
        TokenPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(dataUri)).AsSpan(0, 8));

    private static string NoSpaces(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>Sostituisce le immagini data: con segnaposto brevi, da mostrare negli editor.</summary>
    public static (string Html, Dictionary<string, string> Images) CollapseImages(string html)
    {
        var images = new Dictionary<string, string>();
        var outHtml = DataUri().Replace(html, m =>
        {
            var uri = NoSpaces(m.Value);
            var t = TokenFor(uri);
            images[t] = uri;
            return t;
        });
        return (outHtml, images);
    }

    /// <summary>Rimette le immagini al posto dei segnaposto.</summary>
    public static string ExpandImages(string html, IReadOnlyDictionary<string, string> images)
    {
        if (images.Count == 0 || !html.Contains(TokenPrefix, StringComparison.Ordinal)) return html;
        foreach (var (t, uri) in images) html = html.Replace(t, uri, StringComparison.Ordinal);
        return html;
    }

    /// <summary>Il tag di un'immagine da incorporare.</summary>
    public static string ImageTag(string source, string alt = "", string maxWidth = "100%") =>
        $"<img src=\"{source}\" alt=\"{Escape(alt)}\" style=\"max-width:{maxWidth};height:auto\">";

    public sealed record InlineImage(string ContentId, string MimeType, byte[] Data);

    /// <summary>Le immagini data: diventano parti cid: (molti programmi di posta, Gmail compreso, non mostrano i data:).</summary>
    public static (string Html, List<InlineImage> Images) ExtractInline(string html, string domain)
    {
        var images = new List<InlineImage>();
        var byUri = new Dictionary<string, string>();
        var outHtml = DataUri().Replace(html, m =>
        {
            var uri = NoSpaces(m.Value);
            if (byUri.TryGetValue(uri, out var known)) return "cid:" + known;
            byte[] data;
            try { data = Convert.FromBase64String(NoSpaces(m.Groups[2].Value)); }
            catch (FormatException) { return m.Value; }
            var cid = $"img{images.Count + 1}.{Guid.NewGuid().ToString("N")[..12]}@{domain}";
            images.Add(new InlineImage(cid, m.Groups[1].Value.ToLowerInvariant(), data));
            byUri[uri] = cid;
            return "cid:" + cid;
        });
        return (outHtml, images);
    }

    /// <summary>Un frammento HTML diventa un documento completo, con uno stile di base leggibile ovunque.</summary>
    public static string Document(string fragment)
    {
        if (fragment.Contains("<html", StringComparison.OrdinalIgnoreCase)) return fragment;
        return "<!doctype html>\n<html><head><meta charset=\"utf-8\"></head>\n"
             + "<body style=\"font-family:-apple-system,'Segoe UI',Helvetica,Arial,sans-serif;font-size:14px;line-height:1.45\">\n"
             + fragment + "\n</body></html>";
    }

    /// <summary>Il corpo HTML di un messaggio scritto in testo semplice ma con una firma HTML (null se la firma non c'è più).</summary>
    public static string? Render(string plainBody, string signatureBlock, string quote, string signatureHtml)
    {
        if (signatureBlock.Length == 0 || signatureHtml.Length == 0) return null;
        var at = SignatureInsertion.Locate(signatureBlock, plainBody, quote);
        if (at < 0) return null;
        return Escape(plainBody[..at]) + SignatureInsertion.HtmlBlock(signatureHtml) + Escape(plainBody[(at + signatureBlock.Length)..]);
    }
}
