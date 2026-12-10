import Foundation

public struct CalendarEvent: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var title: String
    public var start: Date
    /// Per gli eventi di un giorno intero è la mezzanotte del giorno successivo all'ultimo.
    public var end: Date
    public var allDay: Bool
    public var location: String
    public var notes: String
    public var colorIndex: Int

    public init(id: String = UUID().uuidString, title: String, start: Date, end: Date, allDay: Bool = false,
                location: String = "", notes: String = "", colorIndex: Int = 0) {
        self.id = id; self.title = title; self.start = start; self.end = end; self.allDay = allDay
        self.location = location; self.notes = notes; self.colorIndex = colorIndex
    }

    public func occurs(on day: Date, calendar: Calendar = .current) -> Bool {
        let dayStart = calendar.startOfDay(for: day)
        guard let dayEnd = calendar.date(byAdding: .day, value: 1, to: dayStart) else { return false }
        return start < dayEnd && (allDay ? end > dayStart : end >= dayStart)
    }
}

public struct Contact: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var email: String
    public var phone: String
    public var company: String
    public var notes: String
    /// Raccolto automaticamente dalla posta, non ancora salvato dall'utente.
    public var isAuto: Bool
    public var useCount: Int

    public init(id: String = UUID().uuidString, name: String, email: String, phone: String = "", company: String = "",
                notes: String = "", isAuto: Bool = false, useCount: Int = 0) {
        self.id = id; self.name = name; self.email = email; self.phone = phone; self.company = company
        self.notes = notes; self.isAuto = isAuto; self.useCount = useCount
    }

    public var display: String { name.isEmpty ? email : name }
}

private func unfoldLines(_ text: String) -> [String] {
    var lines: [String] = []
    for line in text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n") {
        if (line.hasPrefix(" ") || line.hasPrefix("\t")), !lines.isEmpty { lines[lines.count - 1] += line.dropFirst() }
        else { lines.append(line) }
    }
    return lines
}

private func splitProperty(_ line: String) -> (name: String, params: [String: String], value: String)? {
    guard let colon = line.firstIndex(of: ":") else { return nil }
    let head = line[..<colon].components(separatedBy: ";")
    var params: [String: String] = [:]
    for p in head.dropFirst() {
        let kv = p.components(separatedBy: "=")
        params[kv[0].uppercased()] = kv.count > 1 ? kv[1] : ""
    }
    return (head[0].uppercased(), params, String(line[line.index(after: colon)...]))
}

private func unescape(_ s: String) -> String {
    s.replacingOccurrences(of: "\\n", with: "\n").replacingOccurrences(of: "\\N", with: "\n")
        .replacingOccurrences(of: "\\,", with: ",").replacingOccurrences(of: "\\;", with: ";").replacingOccurrences(of: "\\\\", with: "\\")
}

private func escape(_ s: String) -> String {
    s.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: ";", with: "\\;")
        .replacingOccurrences(of: ",", with: "\\,").replacingOccurrences(of: "\n", with: "\\n")
}

/// Import ed export di eventi in formato iCalendar (.ics).
public enum ICS {
    private static func formatter(_ format: String, _ zone: TimeZone?) -> DateFormatter {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = zone ?? .current
        f.dateFormat = format
        return f
    }

    static func parseDate(_ value: String, params: [String: String]) -> (date: Date, allDay: Bool)? {
        let v = value.trimmingCharacters(in: .whitespaces)
        if v.count == 8, let d = formatter("yyyyMMdd", nil).date(from: v) { return (d, true) }
        if v.hasSuffix("Z"), let d = formatter("yyyyMMdd'T'HHmmss'Z'", TimeZone(secondsFromGMT: 0)).date(from: v) { return (d, false) }
        let zone = params["TZID"].flatMap { TimeZone(identifier: $0) }
        if let d = formatter("yyyyMMdd'T'HHmmss", zone).date(from: v) { return (d, false) }
        return nil
    }

    public static func parse(_ text: String) -> [CalendarEvent] {
        var events: [CalendarEvent] = []
        var current: CalendarEvent?
        var hasEnd = false
        for line in unfoldLines(text) {
            if line.uppercased() == "BEGIN:VEVENT" {
                current = CalendarEvent(title: "", start: Date(), end: Date()); hasEnd = false; continue
            }
            if line.uppercased() == "END:VEVENT" {
                if var e = current {
                    if !hasEnd { e.end = e.start.addingTimeInterval(e.allDay ? 86400 : 3600) }
                    if e.title.isEmpty { e.title = "(senza titolo)" }
                    events.append(e)
                }
                current = nil; continue
            }
            guard current != nil, let p = splitProperty(line) else { continue }
            switch p.name {
            case "SUMMARY": current?.title = unescape(p.value)
            case "LOCATION": current?.location = unescape(p.value)
            case "DESCRIPTION": current?.notes = unescape(p.value)
            case "DTSTART":
                if let d = parseDate(p.value, params: p.params) { current?.start = d.date; current?.allDay = d.allDay }
            case "DTEND":
                if let d = parseDate(p.value, params: p.params) { current?.end = d.date; hasEnd = true }
            default: break
            }
        }
        return events
    }

    public static func export(_ events: [CalendarEvent]) -> String {
        let utc = formatter("yyyyMMdd'T'HHmmss'Z'", TimeZone(secondsFromGMT: 0))
        let day = formatter("yyyyMMdd", nil)
        var out = ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Inbooox//IT"]
        for e in events {
            out.append("BEGIN:VEVENT")
            out.append("UID:\(e.id)@inbooox")
            out.append("DTSTAMP:\(utc.string(from: Date()))")
            if e.allDay {
                out.append("DTSTART;VALUE=DATE:\(day.string(from: e.start))")
                out.append("DTEND;VALUE=DATE:\(day.string(from: e.end))")
            } else {
                out.append("DTSTART:\(utc.string(from: e.start))")
                out.append("DTEND:\(utc.string(from: e.end))")
            }
            out.append("SUMMARY:\(escape(e.title))")
            if !e.location.isEmpty { out.append("LOCATION:\(escape(e.location))") }
            if !e.notes.isEmpty { out.append("DESCRIPTION:\(escape(e.notes))") }
            out.append("END:VEVENT")
        }
        out.append("END:VCALENDAR")
        return out.joined(separator: "\r\n") + "\r\n"
    }
}

/// Import ed export di contatti in formato vCard (.vcf).
public enum VCard {
    public static func parse(_ text: String) -> [Contact] {
        var contacts: [Contact] = []
        var current: Contact?
        for line in unfoldLines(text) {
            if line.uppercased() == "BEGIN:VCARD" { current = Contact(name: "", email: ""); continue }
            if line.uppercased() == "END:VCARD" {
                if let c = current, !(c.name.isEmpty && c.email.isEmpty) { contacts.append(c) }
                current = nil; continue
            }
            guard current != nil, let p = splitProperty(line) else { continue }
            let name = p.name.components(separatedBy: ".").last ?? p.name
            switch name {
            case "FN": current?.name = unescape(p.value)
            case "N":
                if current?.name.isEmpty == true {
                    let bits = p.value.components(separatedBy: ";").map(unescape)
                    current?.name = [bits.count > 1 ? bits[1] : "", bits[0]].filter { !$0.isEmpty }.joined(separator: " ")
                }
            case "EMAIL": if current?.email.isEmpty == true { current?.email = p.value.trimmingCharacters(in: .whitespaces) }
            case "TEL": if current?.phone.isEmpty == true { current?.phone = p.value.trimmingCharacters(in: .whitespaces) }
            case "ORG": current?.company = unescape(p.value.components(separatedBy: ";")[0])
            case "NOTE": current?.notes = unescape(p.value)
            default: break
            }
        }
        return contacts
    }

    public static func export(_ contacts: [Contact]) -> String {
        var out: [String] = []
        for c in contacts {
            out += ["BEGIN:VCARD", "VERSION:3.0", "FN:\(escape(c.display))", "N:\(escape(c.display));;;;"]
            if !c.email.isEmpty { out.append("EMAIL;TYPE=INTERNET:\(c.email)") }
            if !c.phone.isEmpty { out.append("TEL:\(c.phone)") }
            if !c.company.isEmpty { out.append("ORG:\(escape(c.company))") }
            if !c.notes.isEmpty { out.append("NOTE:\(escape(c.notes))") }
            out.append("END:VCARD")
        }
        return out.joined(separator: "\r\n") + "\r\n"
    }
}
