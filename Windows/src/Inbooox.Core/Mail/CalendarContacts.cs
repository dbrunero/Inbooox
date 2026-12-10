using System.Globalization;
using System.Text;

namespace Inbooox.Core;

internal static class CardText
{
    public static List<string> Unfold(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if ((line.StartsWith(' ') || line.StartsWith('\t')) && lines.Count > 0) lines[^1] += line[1..];
            else lines.Add(line);
        }
        return lines;
    }

    public static (string Name, Dictionary<string, string> Params, string Value)? Split(string line)
    {
        var colon = line.IndexOf(':');
        if (colon < 0) return null;
        var head = line[..colon].Split(';');
        var ps = new Dictionary<string, string>();
        foreach (var p in head.Skip(1))
        {
            var kv = p.Split('=', 2);
            ps[kv[0].ToUpperInvariant()] = kv.Length > 1 ? kv[1] : "";
        }
        return (head[0].ToUpperInvariant(), ps, line[(colon + 1)..]);
    }

    public static string Unescape(string s) =>
        s.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    public static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");
}

/// <summary>Import ed export di eventi in formato iCalendar (.ics).</summary>
public static class Ics
{
    internal static (DateTime Date, bool AllDay)? ParseDate(string value, Dictionary<string, string> ps)
    {
        var v = value.Trim();
        if (v.Length == 8 && DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return (d, true);
        if (v.EndsWith('Z') && DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var u)) return (u.ToLocalTime(), false);
        if (DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            if (ps.TryGetValue("TZID", out var tz))
            {
                try
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(tz);
                    return (TimeZoneInfo.ConvertTime(local, zone, TimeZoneInfo.Local), false);
                }
                catch { }
            }
            return (local, false);
        }
        return null;
    }

    public static List<CalendarEvent> Parse(string text)
    {
        var events = new List<CalendarEvent>();
        CalendarEvent? current = null;
        var hasEnd = false;
        foreach (var line in CardText.Unfold(text))
        {
            var upper = line.Trim().ToUpperInvariant();
            if (upper == "BEGIN:VEVENT") { current = new CalendarEvent(); hasEnd = false; continue; }
            if (upper == "END:VEVENT")
            {
                if (current is not null)
                {
                    if (!hasEnd) current.End = current.Start.Add(current.AllDay ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1));
                    if (string.IsNullOrWhiteSpace(current.Title)) current.Title = "(senza titolo)";
                    events.Add(current);
                }
                current = null;
                continue;
            }
            if (current is null || CardText.Split(line) is not { } p) continue;
            switch (p.Name)
            {
                case "SUMMARY": current.Title = CardText.Unescape(p.Value); break;
                case "LOCATION": current.Location = CardText.Unescape(p.Value); break;
                case "DESCRIPTION": current.Notes = CardText.Unescape(p.Value); break;
                case "DTSTART":
                    if (ParseDate(p.Value, p.Params) is { } s) { current.Start = s.Date; current.AllDay = s.AllDay; }
                    break;
                case "DTEND":
                    if (ParseDate(p.Value, p.Params) is { } e) { current.End = e.Date; hasEnd = true; }
                    break;
            }
        }
        return events;
    }

    public static string Export(IEnumerable<CalendarEvent> events)
    {
        static string Utc(DateTime d) => d.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Inbooox//IT\r\n");
        foreach (var e in events)
        {
            sb.Append("BEGIN:VEVENT\r\n");
            sb.Append($"UID:{e.Id}@inbooox\r\n");
            sb.Append($"DTSTAMP:{Utc(DateTime.Now)}\r\n");
            if (e.AllDay)
            {
                sb.Append($"DTSTART;VALUE=DATE:{e.Start:yyyyMMdd}\r\n");
                sb.Append($"DTEND;VALUE=DATE:{e.End:yyyyMMdd}\r\n");
            }
            else
            {
                sb.Append($"DTSTART:{Utc(e.Start)}\r\n");
                sb.Append($"DTEND:{Utc(e.End)}\r\n");
            }
            sb.Append($"SUMMARY:{CardText.Escape(e.Title)}\r\n");
            if (e.Location.Length > 0) sb.Append($"LOCATION:{CardText.Escape(e.Location)}\r\n");
            if (e.Notes.Length > 0) sb.Append($"DESCRIPTION:{CardText.Escape(e.Notes)}\r\n");
            sb.Append("END:VEVENT\r\n");
        }
        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }
}

/// <summary>Import ed export di contatti in formato vCard (.vcf).</summary>
public static class VCard
{
    public static List<Contact> Parse(string text)
    {
        var contacts = new List<Contact>();
        Contact? current = null;
        foreach (var line in CardText.Unfold(text))
        {
            var upper = line.Trim().ToUpperInvariant();
            if (upper == "BEGIN:VCARD") { current = new Contact(); continue; }
            if (upper == "END:VCARD")
            {
                if (current is not null && !(current.Name.Length == 0 && current.Email.Length == 0)) contacts.Add(current);
                current = null;
                continue;
            }
            if (current is null || CardText.Split(line) is not { } p) continue;
            var name = p.Name.Split('.').Last();
            switch (name)
            {
                case "FN": current.Name = CardText.Unescape(p.Value); break;
                case "N" when current.Name.Length == 0:
                    var bits = p.Value.Split(';').Select(CardText.Unescape).ToArray();
                    current.Name = string.Join(' ', new[] { bits.Length > 1 ? bits[1] : "", bits[0] }.Where(x => x.Length > 0));
                    break;
                case "EMAIL" when current.Email.Length == 0: current.Email = p.Value.Trim(); break;
                case "TEL" when current.Phone.Length == 0: current.Phone = p.Value.Trim(); break;
                case "ORG": current.Company = CardText.Unescape(p.Value.Split(';')[0]); break;
                case "NOTE": current.Notes = CardText.Unescape(p.Value); break;
            }
        }
        return contacts;
    }

    public static string Export(IEnumerable<Contact> contacts)
    {
        var sb = new StringBuilder();
        foreach (var c in contacts)
        {
            sb.Append($"BEGIN:VCARD\r\nVERSION:3.0\r\nFN:{CardText.Escape(c.Display)}\r\nN:{CardText.Escape(c.Display)};;;;\r\n");
            if (c.Email.Length > 0) sb.Append($"EMAIL;TYPE=INTERNET:{c.Email}\r\n");
            if (c.Phone.Length > 0) sb.Append($"TEL:{c.Phone}\r\n");
            if (c.Company.Length > 0) sb.Append($"ORG:{CardText.Escape(c.Company)}\r\n");
            if (c.Notes.Length > 0) sb.Append($"NOTE:{CardText.Escape(c.Notes)}\r\n");
            sb.Append("END:VCARD\r\n");
        }
        return sb.ToString();
    }
}
