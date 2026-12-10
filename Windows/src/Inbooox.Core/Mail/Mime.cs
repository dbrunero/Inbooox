using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.Utils;

namespace Inbooox.Core;

public static partial class MimeHelpers
{
    /// <summary>I messaggi si scrivono sempre con CRLF (RFC 5322), su qualunque sistema: così sono identici byte per byte ovunque.</summary>
    public static readonly FormatOptions Crlf = CreateCrlf();
    private static FormatOptions CreateCrlf() { var o = FormatOptions.Default.Clone(); o.NewLineFormat = NewLineFormat.Dos; return o; }

    public static EmailAddress ToAddress(MailboxAddress m) => new(m.Name ?? "", m.Address ?? "");

    public static List<EmailAddress> ToAddresses(InternetAddressList? list) =>
        list?.Mailboxes.Select(ToAddress).ToList() ?? [];

    /// <summary>Interpreta un'intestazione o un campo "A:" scritto a mano ("Nome &lt;a@b&gt;, c@d").</summary>
    public static List<EmailAddress> ParseAddresses(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (InternetAddressList.TryParse(text, out var list)) return ToAddresses(list).Where(a => a.Email.Contains('@')).ToList();
        return text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim()).Where(p => p.Contains('@')).Select(p => new EmailAddress(p)).ToList();
    }

    public static bool LooksBulk(HeaderList h)
    {
        if (h.Contains("List-Unsubscribe") || h.Contains("List-Id")) return true;
        var precedence = (h["Precedence"] ?? "").Trim().ToLowerInvariant();
        return precedence is "bulk" or "list";
    }

    public static MailPriority PriorityOf(HeaderList h)
    {
        var x = (h["X-Priority"] ?? "").Trim();
        var importance = ((h["Importance"] ?? "") + " " + (h["Priority"] ?? "")).ToLowerInvariant();
        if (x.StartsWith('1') || x.StartsWith('2') || importance.Contains("high") || (importance.Contains("urgent") && !importance.Contains("non-urgent")))
            return MailPriority.High;
        if (x.StartsWith('4') || x.StartsWith('5') || importance.Contains("low") || importance.Contains("non-urgent"))
            return MailPriority.Low;
        return MailPriority.Normal;
    }

    [GeneratedRegex(@"<(style|script|head)[^>]*>[\s\S]*?</\1>|<!--[\s\S]*?-->", RegexOptions.IgnoreCase)] private static partial Regex Blocks();
    [GeneratedRegex(@"<(br|/p|/div|/tr|/h[1-6]|/li)[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"[ \t]+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\n\s*\n\s*\n+")] private static partial Regex Paragraphs();

    public static string HtmlToText(string html)
    {
        var s = Blocks().Replace(html, " ");
        s = Breaks().Replace(s, "\n");
        s = Tags().Replace(s, "");
        s = System.Net.WebUtility.HtmlDecode(s);
        s = Spaces().Replace(s, " ");
        s = Paragraphs().Replace(s, "\n\n");
        return s.Trim();
    }
}

public sealed class MailAttachment
{
    public int Id { get; init; }
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public byte[] Data { get; init; } = [];
    public string? ContentId { get; init; }
    public bool IsInline { get; init; }
}

/// <summary>Un messaggio RFC 822 interpretato, pronto per essere mostrato.</summary>
public sealed class ParsedMessage
{
    public string Subject { get; }
    public EmailAddress From { get; }
    public List<EmailAddress> To { get; }
    public List<EmailAddress> Cc { get; }
    public List<EmailAddress> ReplyTo { get; }
    public DateTime? Date { get; }
    /// <summary>Message-ID come compare nell'intestazione, con le parentesi angolari (come sulla versione Mac).</summary>
    public string MessageId { get; }
    public string InReplyTo { get; }
    public string References { get; }
    public string? TextBody { get; }
    public string? HtmlBody { get; }
    public List<MailAttachment> Attachments { get; } = [];
    public bool IsBulk { get; }
    public MailPriority Priority { get; }
    /// <summary>A chi mandare la conferma di lettura, se il mittente l'ha chiesta.</summary>
    public EmailAddress? ReceiptTo { get; }

    public ParsedMessage(byte[] raw)
    {
        MimeMessage message;
        try { message = MimeMessage.Load(new MemoryStream(raw)); }
        catch { message = new MimeMessage(); }
        var h = message.Headers;
        Subject = message.Subject ?? "";
        From = message.From.Mailboxes.Select(MimeHelpers.ToAddress).FirstOrDefault() ?? new EmailAddress("");
        To = MimeHelpers.ToAddresses(message.To);
        Cc = MimeHelpers.ToAddresses(message.Cc);
        ReplyTo = MimeHelpers.ToAddresses(message.ReplyTo);
        Date = h.Contains(HeaderId.Date) ? message.Date.UtcDateTime : null;
        MessageId = (h["Message-ID"] ?? "").Trim();
        InReplyTo = (h["In-Reply-To"] ?? "").Trim();
        References = (h["References"] ?? "").Trim();
        IsBulk = MimeHelpers.LooksBulk(h);
        Priority = MimeHelpers.PriorityOf(h);
        ReceiptTo = MimeHelpers.ParseAddresses(h["Disposition-Notification-To"]).FirstOrDefault();
        TextBody = message.TextBody;
        HtmlBody = message.HtmlBody;

        var n = 0;
        foreach (var entity in message.BodyParts)
        {
            if (entity is not MimePart part) continue;
            if (part is TextPart text && !part.IsAttachment && (text.IsPlain || text.IsHtml)) continue;
            using var ms = new MemoryStream();
            try { part.Content?.DecodeTo(ms); } catch { continue; }
            n++;
            var type = part.ContentType.MimeType.ToLowerInvariant();
            var ext = type.Split('/').Last();
            Attachments.Add(new MailAttachment
            {
                Id = n,
                FileName = part.FileName ?? $"allegato-{n}.{(ext == "rfc822" ? "eml" : ext)}",
                MimeType = type,
                Data = ms.ToArray(),
                ContentId = part.ContentId,
                IsInline = !part.IsAttachment && !string.IsNullOrEmpty(part.ContentId),
            });
        }
        foreach (var embedded in message.BodyParts.OfType<MessagePart>())
        {
            using var ms = new MemoryStream();
            embedded.Message?.WriteTo(MimeHelpers.Crlf, ms);
            n++;
            Attachments.Add(new MailAttachment { Id = n, FileName = $"messaggio-{n}.eml", MimeType = "message/rfc822", Data = ms.ToArray() });
        }
    }

    public string PlainText =>
        !string.IsNullOrWhiteSpace(TextBody) ? TextBody : (HtmlBody is null ? "" : MimeHelpers.HtmlToText(HtmlBody));

    public string Snippet
    {
        get
        {
            var flat = string.Join(' ', PlainText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return flat.Length > 220 ? flat[..220] : flat;
        }
    }

    public bool HasRealAttachments => Attachments.Any(a => !a.IsInline);
}

public sealed class OutgoingAttachment
{
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "application/octet-stream";
    public byte[] Data { get; init; } = [];
}

/// <summary>Un messaggio in uscita, da trasformare in RFC 822.</summary>
public sealed class OutgoingMessage
{
    public EmailAddress From { get; set; } = new("");
    public List<EmailAddress> To { get; set; } = [];
    public List<EmailAddress> Cc { get; set; } = [];
    public List<EmailAddress> Bcc { get; set; } = [];
    public string Subject { get; set; } = "";
    public string TextBody { get; set; } = "";
    /// <summary>Versione HTML del messaggio (facoltativa): le immagini data: vengono inviate come parti incorporate.</summary>
    public string? HtmlBody { get; set; }
    public List<OutgoingAttachment> Attachments { get; set; } = [];
    public string InReplyTo { get; set; } = "";
    public string References { get; set; } = "";
    public DateTime Date { get; set; } = DateTime.Now;
    public MailPriority Priority { get; set; } = MailPriority.Normal;
    /// <summary>Chiede al destinatario una conferma di lettura (può sempre rifiutarla).</summary>
    public bool RequestReadReceipt { get; set; }
    public string MessageId { get; set; } = "";

    public IReadOnlyList<string> Recipients => To.Concat(Cc).Concat(Bcc).Select(a => a.Email).Where(e => e.Length > 0).ToList();

    private static MailboxAddress Box(EmailAddress a) => new(a.Name, a.Email);

    public MimeMessage ToMime()
    {
        var m = new MimeMessage();
        m.From.Add(Box(From));
        m.To.AddRange(To.Select(Box));
        m.Cc.AddRange(Cc.Select(Box));
        m.Subject = Subject;
        m.Date = new DateTimeOffset(Date);
        var domain = From.Email.Contains('@') ? From.Email.Split('@').Last() : "inbooox.local";
        if (MessageId.Length == 0) MessageId = "<" + MimeUtils.GenerateMessageId(domain) + ">";
        m.Headers[HeaderId.MessageId] = MessageId;
        if (InReplyTo.Length > 0) m.Headers[HeaderId.InReplyTo] = InReplyTo;
        if (References.Length > 0) m.Headers[HeaderId.References] = References;
        switch (Priority)
        {
            case MailPriority.High:
                m.Headers.Add("X-Priority", "1 (Highest)"); m.Headers.Add("Importance", "high"); m.Headers.Add("Priority", "urgent"); break;
            case MailPriority.Low:
                m.Headers.Add("X-Priority", "5 (Lowest)"); m.Headers.Add("Importance", "low"); m.Headers.Add("Priority", "non-urgent"); break;
        }
        if (RequestReadReceipt) m.Headers.Add("Disposition-Notification-To", Box(From).ToString(true));
        m.Headers.Add("X-Mailer", "Inbooox");

        var builder = new BodyBuilder { TextBody = TextBody.Replace("\r\n", "\n").Replace("\n", "\r\n") };
        if (!string.IsNullOrEmpty(HtmlBody))
        {
            // multipart/alternative: testo e HTML; con immagini, l'HTML sta in un multipart/related insieme a loro.
            var (html, images) = HtmlMail.ExtractInline(HtmlMail.Document(HtmlBody), domain);
            builder.HtmlBody = html.Replace("\r\n", "\n").Replace("\n", "\r\n");
            var n = 0;
            foreach (var image in images)
            {
                var ext = image.MimeType.Split('/').Last() switch { "jpeg" => "jpg", "svg+xml" => "svg", var e => e };
                var res = builder.LinkedResources.Add($"immagine{++n}.{ext}", image.Data, ContentType.Parse(image.MimeType));
                res.ContentId = image.ContentId;
            }
        }
        foreach (var a in Attachments) builder.Attachments.Add(a.FileName, a.Data, ContentType.Parse(a.MimeType));
        m.Body = builder.ToMessageBody();
        return m;
    }

    public byte[] Build()
    {
        using var ms = new MemoryStream();
        ToMime().WriteTo(MimeHelpers.Crlf, ms);
        return ms.ToArray();
    }
}

/// <summary>Conferma di lettura (RFC 8098) da inviare, su scelta dell'utente, a chi l'ha richiesta.</summary>
public static class ReadReceipt
{
    public static (byte[] Raw, string Recipient)? Build(ParsedMessage original, EmailAddress me)
    {
        if (original.ReceiptTo is not { } target || !target.Email.Contains('@')) return null;
        var m = new MimeMessage();
        m.From.Add(new MailboxAddress(me.Name, me.Email));
        m.To.Add(new MailboxAddress(target.Name, target.Email));
        m.Subject = "Letto: " + original.Subject;
        m.Date = DateTimeOffset.Now;
        var domain = me.Email.Contains('@') ? me.Email.Split('@').Last() : "inbooox.local";
        m.Headers[HeaderId.MessageId] = "<" + MimeUtils.GenerateMessageId(domain) + ">";
        if (original.MessageId.Length > 0)
        {
            m.Headers[HeaderId.InReplyTo] = original.MessageId;
            m.Headers[HeaderId.References] = original.MessageId;
        }
        var report = new MultipartReport("disposition-notification");
        report.Add(new TextPart("plain")
        {
            Text = $"Il messaggio \"{original.Subject}\" inviato a {me.Email} è stato visualizzato il {DateTime.Now:dd/MM/yyyy HH:mm}.\r\n" +
                   "Questa conferma non garantisce che il contenuto sia stato letto o compreso.",
        });
        var fields = new StringBuilder();
        fields.Append("Reporting-UA: Inbooox\r\n");
        fields.Append($"Final-Recipient: rfc822;{me.Email}\r\n");
        if (original.MessageId.Length > 0) fields.Append($"Original-Message-ID: {original.MessageId}\r\n");
        fields.Append("Disposition: manual-action/MDN-sent-manually; displayed\r\n");
        report.Add(new MimePart("message", "disposition-notification")
        {
            Content = new MimeContent(new MemoryStream(Encoding.ASCII.GetBytes(fields.ToString()))),
        });
        m.Body = report;
        using var ms = new MemoryStream();
        m.WriteTo(MimeHelpers.Crlf, ms);
        return (ms.ToArray(), target.Email);
    }
}
