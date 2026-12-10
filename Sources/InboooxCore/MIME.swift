import Foundation

// MARK: - Intestazioni

public struct HeaderField: Sendable {
    public var name: String
    public var value: String
}

public struct MIMEHeaders: Sendable {
    public var fields: [HeaderField] = []

    public init() {}

    public init(data: Data) {
        let text = (String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) ?? "")
            .replacingOccurrences(of: "\r\n", with: "\n")
        var current: HeaderField?
        for line in text.components(separatedBy: "\n") {
            if line.isEmpty { continue }
            if line.hasPrefix(" ") || line.hasPrefix("\t") {
                current?.value += " " + line.trimmingCharacters(in: .whitespaces)
                continue
            }
            if let c = current { fields.append(c) }
            if let colon = line.firstIndex(of: ":") {
                current = HeaderField(name: String(line[..<colon]).trimmingCharacters(in: .whitespaces),
                                      value: String(line[line.index(after: colon)...]).trimmingCharacters(in: .whitespaces))
            } else {
                current = nil
            }
        }
        if let c = current { fields.append(c) }
    }

    public subscript(name: String) -> String? {
        let n = name.lowercased()
        return fields.first { $0.name.lowercased() == n }?.value
    }
}

// MARK: - Codifiche

public enum MIMECoding {
    public static func encoding(forCharset name: String?) -> String.Encoding {
        guard let name, !name.isEmpty else { return .utf8 }
        let cf = CFStringConvertIANACharSetNameToEncoding(name as CFString)
        if cf == kCFStringEncodingInvalidId { return .utf8 }
        return String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(cf))
    }

    public static func decodeString(_ data: Data, charset: String?) -> String {
        if let s = String(data: data, encoding: encoding(forCharset: charset)) { return s }
        if let s = String(data: data, encoding: .utf8) { return s }
        if let s = String(data: data, encoding: .windowsCP1252) { return s }
        return String(decoding: data, as: UTF8.self)
    }

    private static func hex(_ c: UInt8) -> UInt8? {
        switch c {
        case 48...57: return c - 48
        case 65...70: return c - 55
        case 97...102: return c - 87
        default: return nil
        }
    }

    public static func decodeQuotedPrintable(_ data: Data) -> Data {
        let b = [UInt8](data)
        var out = [UInt8]()
        out.reserveCapacity(b.count)
        var i = 0
        while i < b.count {
            let c = b[i]
            if c == 61 {
                if i + 2 < b.count, let h = hex(b[i + 1]), let l = hex(b[i + 2]) { out.append(h << 4 | l); i += 3; continue }
                if i + 1 < b.count, b[i + 1] == 10 { i += 2; continue }
                if i + 2 < b.count, b[i + 1] == 13, b[i + 2] == 10 { i += 3; continue }
                if i + 1 == b.count { i += 1; continue }
            }
            out.append(c)
            i += 1
        }
        return Data(out)
    }

    public static func decodeBase64(_ text: String) -> Data? {
        var s = text.filter { !$0.isWhitespace }
        while s.count % 4 != 0 { s.append("=") }
        return Data(base64Encoded: s, options: .ignoreUnknownCharacters)
    }

    private static let encodedWord = try! NSRegularExpression(pattern: "=\\?([^?\\s]+)\\?([bBqQ])\\?([^?]*)\\?=")

    /// Decodifica le parole codificate RFC 2047 (`=?UTF-8?B?...?=`).
    public static func decodeEncodedWords(_ s: String) -> String {
        guard s.contains("=?") else { return s }
        let ns = s as NSString
        var result = ""
        var last = 0
        var previousWasEncoded = false
        for m in encodedWord.matches(in: s, range: NSRange(location: 0, length: ns.length)) {
            let between = ns.substring(with: NSRange(location: last, length: m.range.location - last))
            if !(previousWasEncoded && between.trimmingCharacters(in: .whitespaces).isEmpty) { result += between }
            let charset = ns.substring(with: m.range(at: 1))
            let kind = ns.substring(with: m.range(at: 2)).lowercased()
            let payload = ns.substring(with: m.range(at: 3))
            let data: Data? = kind == "b"
                ? decodeBase64(payload)
                : decodeQuotedPrintable(Data(payload.replacingOccurrences(of: "_", with: " ").utf8))
            result += data.map { decodeString($0, charset: charset.components(separatedBy: "*")[0]) } ?? ns.substring(with: m.range)
            last = m.range.location + m.range.length
            previousWasEncoded = true
        }
        result += ns.substring(from: last)
        return result
    }

    /// Divide su un separatore ignorando ciò che sta tra virgolette o parentesi angolari.
    static func splitOutsideQuotes(_ s: String, separator: Character, angle: Bool = false) -> [String] {
        var parts: [String] = []
        var current = ""
        var inQuotes = false
        var inAngle = false
        var previous: Character = " "
        for ch in s {
            if ch == "\"" && previous != "\\" { inQuotes.toggle() }
            else if angle && !inQuotes && ch == "<" { inAngle = true }
            else if angle && !inQuotes && ch == ">" { inAngle = false }
            if ch == separator && !inQuotes && !inAngle { parts.append(current); current = "" }
            else { current.append(ch) }
            previous = ch
        }
        parts.append(current)
        return parts
    }

    static func unquote(_ s: String) -> String {
        var v = s.trimmingCharacters(in: .whitespaces)
        if v.count >= 2, v.hasPrefix("\""), v.hasSuffix("\"") {
            v = String(v.dropFirst().dropLast()).replacingOccurrences(of: "\\\"", with: "\"").replacingOccurrences(of: "\\\\", with: "\\")
        }
        return v
    }

    /// Valore con parametri, es. `multipart/mixed; boundary="x"` (con supporto RFC 2231).
    public static func parseParameterized(_ header: String) -> (value: String, params: [String: String]) {
        let pieces = splitOutsideQuotes(header, separator: ";")
        let value = pieces[0].trimmingCharacters(in: .whitespaces).lowercased()
        var plain: [String: String] = [:]
        var segments: [String: [(index: Int, encoded: Bool, text: String)]] = [:]
        for piece in pieces.dropFirst() {
            guard let eq = piece.firstIndex(of: "=") else { continue }
            let key = piece[..<eq].trimmingCharacters(in: .whitespaces).lowercased()
            let raw = unquote(String(piece[piece.index(after: eq)...]))
            if key.contains("*") {
                let bits = key.components(separatedBy: "*")
                let index = bits.count > 1 ? Int(bits[1]) ?? 0 : 0
                segments[bits[0], default: []].append((index, key.hasSuffix("*"), raw))
            } else {
                plain[key] = decodeEncodedWords(raw)
            }
        }
        for (key, list) in segments {
            let ordered = list.sorted { $0.index < $1.index }
            var charset: String?
            var bytes = Data()
            for (n, seg) in ordered.enumerated() {
                var text = seg.text
                if seg.encoded {
                    if n == 0 {
                        let bits = text.components(separatedBy: "'")
                        if bits.count >= 3 { charset = bits[0]; text = bits[2...].joined(separator: "'") }
                    }
                    bytes.append(decodePercent(text))
                } else {
                    bytes.append(Data(text.utf8))
                }
            }
            plain[key] = decodeString(bytes, charset: charset)
        }
        return (value, plain)
    }

    static func decodePercent(_ s: String) -> Data {
        let b = [UInt8](s.utf8)
        var out = [UInt8]()
        var i = 0
        while i < b.count {
            if b[i] == 37, i + 2 < b.count, let h = hex(b[i + 1]), let l = hex(b[i + 2]) {
                out.append(h << 4 | l); i += 3
            } else { out.append(b[i]); i += 1 }
        }
        return Data(out)
    }

    public static func parseAddresses(_ header: String?) -> [MailAddress] {
        guard let header, !header.trimmingCharacters(in: .whitespaces).isEmpty else { return [] }
        var result: [MailAddress] = []
        for piece in splitOutsideQuotes(header, separator: ",", angle: true) {
            let p = piece.trimmingCharacters(in: .whitespacesAndNewlines)
            if p.isEmpty { continue }
            if let lt = p.lastIndex(of: "<"), let gt = p.lastIndex(of: ">"), lt < gt {
                let email = String(p[p.index(after: lt)..<gt]).trimmingCharacters(in: .whitespaces)
                let name = decodeEncodedWords(unquote(String(p[..<lt])))
                result.append(MailAddress(name: name == email ? "" : name, email: email))
            } else if p.contains("@") {
                result.append(MailAddress(email: p))
            }
        }
        return result
    }

    private static let dateFormatters: [DateFormatter] = [
        "EEE, d MMM yyyy HH:mm:ss Z", "d MMM yyyy HH:mm:ss Z", "EEE, d MMM yyyy HH:mm Z", "d MMM yyyy HH:mm Z",
        "EEE, d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm:ss zzz", "EEE, d MMM yyyy HH:mm:ss", "EEE d MMM yyyy HH:mm:ss Z",
    ].map { format in
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(secondsFromGMT: 0)
        f.dateFormat = format
        return f
    }

    public static func parseDate(_ header: String?) -> Date? {
        guard var s = header?.trimmingCharacters(in: .whitespaces), !s.isEmpty else { return nil }
        if let paren = s.firstIndex(of: "(") { s = s[..<paren].trimmingCharacters(in: .whitespaces) }
        s = s.split(separator: " ", omittingEmptySubsequences: true).joined(separator: " ")
        for f in dateFormatters { if let d = f.date(from: s) { return d } }
        return nil
    }

    public static let rfc2822: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "EEE, dd MMM yyyy HH:mm:ss Z"
        return f
    }()

    public static func htmlToText(_ html: String) -> String {
        var s = html
        for pattern in ["<style[^>]*>[\\s\\S]*?</style>", "<script[^>]*>[\\s\\S]*?</script>", "<head[^>]*>[\\s\\S]*?</head>", "<!--[\\s\\S]*?-->"] {
            s = s.replacingOccurrences(of: pattern, with: " ", options: [.regularExpression, .caseInsensitive])
        }
        s = s.replacingOccurrences(of: "<(br|/p|/div|/tr|/h[1-6]|/li)[^>]*>", with: "\n", options: [.regularExpression, .caseInsensitive])
        s = s.replacingOccurrences(of: "<[^>]+>", with: "", options: .regularExpression)
        for (entity, char) in ["&nbsp;": " ", "&amp;": "&", "&lt;": "<", "&gt;": ">", "&quot;": "\"", "&#39;": "'", "&apos;": "'",
                               "&egrave;": "è", "&eacute;": "é", "&agrave;": "à", "&ograve;": "ò", "&ugrave;": "ù", "&igrave;": "ì", "&euro;": "€"] {
            s = s.replacingOccurrences(of: entity, with: char)
        }
        s = s.replacingOccurrences(of: "[ \\t]+", with: " ", options: .regularExpression)
        s = s.replacingOccurrences(of: "\\n\\s*\\n\\s*\\n+", with: "\n\n", options: .regularExpression)
        return s.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

// MARK: - Parti MIME

public struct MIMEPart: Sendable {
    public var headers: MIMEHeaders
    public var type: String
    public var params: [String: String]
    public var disposition: String
    public var filename: String?
    public var contentID: String?
    public var body: Data
    public var children: [MIMEPart]

    static func splitHeaderBody(_ data: Data) -> (Data, Data) {
        if data.starts(with: [13, 10]) { return (Data(), data.subdata(in: 2..<data.count)) }
        if data.starts(with: [10]) { return (Data(), data.subdata(in: 1..<data.count)) }
        let crlf = data.range(of: Data([13, 10, 13, 10]))
        let lf = data.range(of: Data([10, 10]))
        let split: Range<Data.Index>?
        switch (crlf, lf) {
        case let (a?, b?): split = a.lowerBound < b.lowerBound ? a : b
        case let (a?, nil): split = a
        case let (nil, b?): split = b
        default: split = nil
        }
        guard let r = split else { return (data, Data()) }
        return (data.subdata(in: 0..<r.lowerBound), data.subdata(in: r.upperBound..<data.count))
    }

    static func splitMultipart(_ body: Data, boundary: String) -> [Data] {
        let delimiter = Data(("--" + boundary).utf8)
        var parts: [Data] = []
        var searchStart = 0
        var partStart: Int?
        while searchStart < body.count, let r = body.range(of: delimiter, in: searchStart..<body.count) {
            let atLineStart = r.lowerBound == 0 || body[r.lowerBound - 1] == 10
            if !atLineStart { searchStart = r.upperBound; continue }
            if let ps = partStart {
                var end = r.lowerBound
                if end > ps, body[end - 1] == 10 { end -= 1 }
                if end > ps, body[end - 1] == 13 { end -= 1 }
                if end >= ps { parts.append(body.subdata(in: ps..<end)) }
            }
            let after = r.upperBound
            if after + 1 < body.count, body[after] == 45, body[after + 1] == 45 { partStart = nil; break }
            var i = after
            while i < body.count, body[i] != 10 { i += 1 }
            partStart = min(i + 1, body.count)
            searchStart = partStart!
        }
        if let ps = partStart, ps < body.count { parts.append(body.subdata(in: ps..<body.count)) }
        return parts
    }

    public static func parse(_ input: Data, depth: Int = 0) -> MIMEPart {
        let data = Data(input)
        let (headerData, bodyData) = splitHeaderBody(data)
        let headers = MIMEHeaders(data: headerData)
        let (type, params) = MIMECoding.parseParameterized(headers["Content-Type"] ?? "text/plain")
        let (disposition, dispositionParams) = MIMECoding.parseParameterized(headers["Content-Disposition"] ?? "")
        var part = MIMEPart(headers: headers, type: type.isEmpty ? "text/plain" : type, params: params,
                            disposition: disposition, filename: dispositionParams["filename"] ?? params["name"],
                            contentID: headers["Content-ID"]?.trimmingCharacters(in: CharacterSet(charactersIn: "<> ")),
                            body: Data(), children: [])
        if type.hasPrefix("multipart/"), let boundary = params["boundary"], depth < 12 {
            part.children = splitMultipart(bodyData, boundary: boundary).map { parse($0, depth: depth + 1) }
            return part
        }
        switch (headers["Content-Transfer-Encoding"] ?? "").lowercased().trimmingCharacters(in: .whitespaces) {
        case "base64":
            part.body = MIMECoding.decodeBase64(String(decoding: bodyData, as: UTF8.self)) ?? bodyData
        case "quoted-printable":
            part.body = MIMECoding.decodeQuotedPrintable(bodyData)
        default:
            part.body = bodyData
        }
        return part
    }
}

public struct MailAttachment: Identifiable, Sendable {
    public var id: Int
    public var filename: String
    public var mimeType: String
    public var data: Data
    public var contentID: String?
    public var isInline: Bool
}

/// Un messaggio RFC 822 interpretato, pronto per essere mostrato.
public struct ParsedMessage: Sendable {
    public var headers: MIMEHeaders
    public var subject: String
    public var from: MailAddress
    public var to: [MailAddress]
    public var cc: [MailAddress]
    public var replyTo: [MailAddress]
    public var date: Date?
    public var messageID: String
    public var inReplyTo: String
    public var references: String
    public var textBody: String?
    public var htmlBody: String?
    public var attachments: [MailAttachment] = []
    public var isBulk: Bool
    public var priority: MailPriority
    /// A chi mandare la conferma di lettura, se il mittente l'ha chiesta.
    public var receiptTo: MailAddress?

    public init(raw: Data) {
        let root = MIMEPart.parse(raw)
        let h = root.headers
        headers = h
        subject = MIMECoding.decodeEncodedWords(h["Subject"] ?? "")
        from = MIMECoding.parseAddresses(h["From"]).first ?? MailAddress(email: "")
        to = MIMECoding.parseAddresses(h["To"])
        cc = MIMECoding.parseAddresses(h["Cc"])
        replyTo = MIMECoding.parseAddresses(h["Reply-To"])
        date = MIMECoding.parseDate(h["Date"])
        messageID = (h["Message-ID"] ?? "").trimmingCharacters(in: .whitespaces)
        inReplyTo = (h["In-Reply-To"] ?? "").trimmingCharacters(in: .whitespaces)
        references = (h["References"] ?? "").trimmingCharacters(in: .whitespaces)
        isBulk = ParsedMessage.looksBulk(h)
        priority = MailPriority(headers: h)
        receiptTo = MIMECoding.parseAddresses(h["Disposition-Notification-To"]).first
        walk(root)
    }

    public static func looksBulk(_ h: MIMEHeaders) -> Bool {
        if h["List-Unsubscribe"] != nil || h["List-Id"] != nil { return true }
        let precedence = (h["Precedence"] ?? "").lowercased()
        return precedence == "bulk" || precedence == "list"
    }

    private mutating func walk(_ part: MIMEPart) {
        if !part.children.isEmpty { part.children.forEach { walk($0) }; return }
        let isAttachment = part.disposition == "attachment"
        if part.type == "text/plain", !isAttachment, textBody == nil {
            textBody = MIMECoding.decodeString(part.body, charset: part.params["charset"])
        } else if part.type == "text/html", !isAttachment, htmlBody == nil {
            htmlBody = MIMECoding.decodeString(part.body, charset: part.params["charset"])
        } else if !part.body.isEmpty || part.filename != nil {
            let n = attachments.count + 1
            let ext = part.type.components(separatedBy: "/").last.map { $0 == "rfc822" ? "eml" : $0 } ?? "bin"
            attachments.append(MailAttachment(id: n, filename: part.filename ?? "allegato-\(n).\(ext)", mimeType: part.type,
                                              data: part.body, contentID: part.contentID,
                                              isInline: part.disposition == "inline" && part.contentID != nil))
        }
    }

    public var plainText: String {
        if let t = textBody, !t.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return t }
        return htmlBody.map(MIMECoding.htmlToText) ?? ""
    }

    public var snippet: String {
        let flat = plainText.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
        return String(flat.prefix(220))
    }

    public var hasRealAttachments: Bool { attachments.contains { !$0.isInline } }
}
