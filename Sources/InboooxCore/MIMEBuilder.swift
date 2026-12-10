import Foundation

public struct OutgoingAttachment: Codable, Hashable, Sendable {
    public var filename: String
    public var mimeType: String
    public var data: Data
    public init(filename: String, mimeType: String, data: Data) {
        self.filename = filename; self.mimeType = mimeType; self.data = data
    }
}

public enum MailPriority: Int, Codable, Sendable, CaseIterable {
    case high, normal, low

    public var title: String {
        switch self {
        case .high: return "Alta"
        case .normal: return "Normale"
        case .low: return "Bassa"
        }
    }

    public init(headers h: MIMEHeaders) {
        let x = (h["X-Priority"] ?? "").trimmingCharacters(in: .whitespaces).prefix(1)
        let importance = ((h["Importance"] ?? "") + " " + (h["Priority"] ?? "")).lowercased()
        if x == "1" || x == "2" || importance.contains("high") || importance.contains("urgent") && !importance.contains("non-urgent") { self = .high }
        else if x == "4" || x == "5" || importance.contains("low") || importance.contains("non-urgent") { self = .low }
        else { self = .normal }
    }
}

/// Un messaggio in uscita, da trasformare in RFC 822.
public struct OutgoingMessage: Sendable {
    public var from: MailAddress
    public var to: [MailAddress]
    public var cc: [MailAddress] = []
    public var bcc: [MailAddress] = []
    public var subject: String
    public var textBody: String
    /// Versione HTML del messaggio (facoltativa): le immagini `data:` vengono inviate come parti incorporate.
    public var htmlBody: String?
    public var attachments: [OutgoingAttachment] = []
    public var inReplyTo: String = ""
    public var references: String = ""
    public var date = Date()
    public var messageID: String
    public var priority = MailPriority.normal
    /// Chiede al destinatario una conferma di lettura (può sempre rifiutarla).
    public var requestReadReceipt = false

    public init(from: MailAddress, to: [MailAddress], subject: String, textBody: String) {
        self.from = from; self.to = to; self.subject = subject; self.textBody = textBody
        let domain = from.email.components(separatedBy: "@").last ?? "inbooox.local"
        messageID = "<\(UUID().uuidString.lowercased())@\(domain.isEmpty ? "inbooox.local" : domain)>"
    }

    public var recipients: [String] { (to + cc + bcc).map(\.email).filter { !$0.isEmpty } }

    static func encodeWord(_ s: String) -> String {
        if s.unicodeScalars.allSatisfy({ $0.isASCII && $0.value >= 32 }) { return s }
        var words: [String] = []
        var chunk = ""
        for ch in s {
            if (chunk + String(ch)).utf8.count > 39 {
                words.append("=?UTF-8?B?\(Data(chunk.utf8).base64EncodedString())?=")
                chunk = ""
            }
            chunk.append(ch)
        }
        if !chunk.isEmpty { words.append("=?UTF-8?B?\(Data(chunk.utf8).base64EncodedString())?=") }
        return words.joined(separator: "\r\n ")
    }

    static func encodeAddress(_ a: MailAddress) -> String {
        if a.name.isEmpty { return a.email }
        let ascii = a.name.unicodeScalars.allSatisfy { $0.isASCII && $0.value >= 32 }
        let name = ascii ? "\"" + a.name.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\"" : encodeWord(a.name)
        return "\(name) <\(a.email)>"
    }

    static func encodeQuotedPrintable(_ text: String) -> String {
        let normalized = text.replacingOccurrences(of: "\r\n", with: "\n")
        var lines: [String] = []
        for line in normalized.components(separatedBy: "\n") {
            let bytes = [UInt8](line.utf8)
            var out = ""
            var column = 0
            for (i, b) in bytes.enumerated() {
                let isLast = i == bytes.count - 1
                var token: String
                if (b >= 33 && b <= 126 && b != 61) || ((b == 32 || b == 9) && !isLast) {
                    token = String(UnicodeScalar(b))
                } else {
                    token = String(format: "=%02X", b)
                }
                if column + token.count > 75 { out += "=\r\n"; column = 0 }
                out += token
                column += token.count
            }
            lines.append(out)
        }
        return lines.joined(separator: "\r\n")
    }

    static func wrapBase64(_ data: Data) -> String {
        data.base64EncodedString(options: [.lineLength76Characters, .endLineWithCarriageReturn, .endLineWithLineFeed])
    }

    public func build() -> Data {
        var h: [String] = []
        h.append("From: \(Self.encodeAddress(from))")
        if !to.isEmpty { h.append("To: " + to.map(Self.encodeAddress).joined(separator: ",\r\n ")) }
        if !cc.isEmpty { h.append("Cc: " + cc.map(Self.encodeAddress).joined(separator: ",\r\n ")) }
        h.append("Subject: \(Self.encodeWord(subject))")
        h.append("Date: \(MIMECoding.rfc2822.string(from: date))")
        h.append("Message-ID: \(messageID)")
        if !inReplyTo.isEmpty { h.append("In-Reply-To: \(inReplyTo)") }
        if !references.isEmpty { h.append("References: \(references)") }
        switch priority {
        case .high: h += ["X-Priority: 1 (Highest)", "Importance: high", "Priority: urgent"]
        case .low: h += ["X-Priority: 5 (Lowest)", "Importance: low", "Priority: non-urgent"]
        case .normal: break
        }
        if requestReadReceipt { h.append("Disposition-Notification-To: \(Self.encodeAddress(from))") }
        h.append("MIME-Version: 1.0")
        h.append("X-Mailer: Inbooox")

        func makeBoundary(_ kind: String) -> String {
            "inbooox-\(kind)-" + UUID().uuidString.lowercased().replacingOccurrences(of: "-", with: "").prefix(20)
        }
        var textPart = "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n"
            + Self.encodeQuotedPrintable(textBody) + "\r\n"
        if let htmlBody, !htmlBody.isEmpty {
            // multipart/alternative: testo e HTML; con immagini, l'HTML sta in un multipart/related insieme a loro.
            let domain = from.email.components(separatedBy: "@").last.flatMap { $0.isEmpty ? nil : $0 } ?? "inbooox.local"
            let (html, images) = HTMLMail.extractInline(HTMLMail.document(htmlBody), domain: domain)
            var htmlPart = "Content-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n"
                + Self.encodeQuotedPrintable(html) + "\r\n"
            if !images.isEmpty {
                let related = makeBoundary("rel")
                var part = "Content-Type: multipart/related; type=\"text/html\";\r\n boundary=\"\(related)\"\r\n\r\n--\(related)\r\n" + htmlPart
                for (i, image) in images.enumerated() {
                    let ext = image.mimeType.components(separatedBy: "/").last.map { $0 == "jpeg" ? "jpg" : $0.replacingOccurrences(of: "svg+xml", with: "svg") } ?? "img"
                    part += "--\(related)\r\nContent-Type: \(image.mimeType)\r\nContent-Transfer-Encoding: base64\r\n"
                        + "Content-ID: <\(image.contentID)>\r\nContent-Disposition: inline; filename=\"immagine\(i + 1).\(ext)\"\r\n\r\n"
                        + Self.wrapBase64(image.data) + "\r\n"
                }
                htmlPart = part + "--\(related)--\r\n"
            }
            let alternative = makeBoundary("alt")
            textPart = "Content-Type: multipart/alternative;\r\n boundary=\"\(alternative)\"\r\n\r\n--\(alternative)\r\n" + textPart
                + "--\(alternative)\r\n" + htmlPart + "--\(alternative)--\r\n"
        }

        var message: String
        if attachments.isEmpty {
            message = h.joined(separator: "\r\n") + "\r\n" + textPart
        } else {
            let boundary = "inbooox-" + UUID().uuidString.lowercased().replacingOccurrences(of: "-", with: "").prefix(24)
            h.append("Content-Type: multipart/mixed; boundary=\"\(boundary)\"")
            message = h.joined(separator: "\r\n") + "\r\n\r\n--\(boundary)\r\n" + textPart
            for a in attachments {
                let safeName = a.filename.replacingOccurrences(of: "\"", with: "'")
                let ascii = safeName.unicodeScalars.allSatisfy { $0.isASCII }
                let encoded = safeName.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? safeName
                let nameParam = ascii ? "filename=\"\(safeName)\"" : "filename*=UTF-8''\(encoded)"
                message += "--\(boundary)\r\nContent-Type: \(a.mimeType)\r\nContent-Transfer-Encoding: base64\r\n"
                    + "Content-Disposition: attachment; \(nameParam)\r\n\r\n" + Self.wrapBase64(a.data) + "\r\n"
            }
            message += "--\(boundary)--\r\n"
        }
        return Data(message.utf8)
    }
}

/// Conferma di lettura (RFC 8098) da inviare, su scelta dell'utente, a chi l'ha richiesta.
public enum ReadReceipt {
    public static func build(for original: ParsedMessage, from me: MailAddress) -> (raw: Data, recipient: String)? {
        guard let target = original.receiptTo, target.email.contains("@") else { return nil }
        let boundary = "inbooox-mdn-" + UUID().uuidString.lowercased().replacingOccurrences(of: "-", with: "").prefix(20)
        let domain = me.email.components(separatedBy: "@").last ?? "inbooox.local"
        let now = MIMECoding.rfc2822.string(from: Date())
        var lines = [
            "From: \(OutgoingMessage.encodeAddress(me))",
            "To: \(OutgoingMessage.encodeAddress(target))",
            "Subject: \(OutgoingMessage.encodeWord("Letto: " + original.subject))",
            "Date: \(now)",
            "Message-ID: <\(UUID().uuidString.lowercased())@\(domain)>",
        ]
        if !original.messageID.isEmpty { lines += ["In-Reply-To: \(original.messageID)", "References: \(original.messageID)"] }
        lines += [
            "MIME-Version: 1.0",
            "Content-Type: multipart/report; report-type=disposition-notification;",
            " boundary=\"\(boundary)\"",
            "",
            "--\(boundary)",
            "Content-Type: text/plain; charset=utf-8",
            "Content-Transfer-Encoding: quoted-printable",
            "",
            OutgoingMessage.encodeQuotedPrintable("Il messaggio \"\(original.subject)\" inviato a \(me.email) è stato visualizzato il \(now).\nQuesta conferma non garantisce che il contenuto sia stato letto o compreso."),
            "--\(boundary)",
            "Content-Type: message/disposition-notification",
            "",
            "Reporting-UA: Inbooox",
            "Final-Recipient: rfc822;\(me.email)",
        ]
        if !original.messageID.isEmpty { lines.append("Original-Message-ID: \(original.messageID)") }
        lines += ["Disposition: manual-action/MDN-sent-manually; displayed", "", "--\(boundary)--", ""]
        return (Data(lines.joined(separator: "\r\n").utf8), target.email)
    }
}
