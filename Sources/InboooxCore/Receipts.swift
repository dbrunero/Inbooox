import Foundation

/// Cosa è successo a un messaggio inviato, per un destinatario.
public enum ReceiptKind: String, Codable, Sendable, CaseIterable {
    case delivered, read, delayed, failed, deleted

    /// Più alto = più informativo: "letto" vince su "consegnato".
    public var rank: Int {
        switch self {
        case .read: return 5
        case .deleted: return 4
        case .failed: return 3
        case .delivered: return 2
        case .delayed: return 1
        }
    }

    public var title: String {
        switch self {
        case .delivered: return "Consegnato"
        case .read: return "Letto"
        case .delayed: return "In ritardo"
        case .failed: return "Non consegnato"
        case .deleted: return "Eliminato senza leggerlo"
        }
    }
}

/// Una ricevuta arrivata: consegna (DSN, RFC 3464) o lettura (MDN, RFC 8098).
public struct ReceiptReport: Hashable, Sendable {
    public var originalMessageID: String
    public var recipient: String
    public var kind: ReceiptKind
    public var date: Date
}

public struct ReceiptEvent: Codable, Hashable, Sendable {
    public var recipient: String
    public var kind: ReceiptKind
    public var date: Date
    public init(recipient: String, kind: ReceiptKind, date: Date) { self.recipient = recipient; self.kind = kind; self.date = date }
}

/// Un messaggio inviato chiedendo ricevuta di consegna e/o di lettura.
public struct TrackedMessage: Identifiable, Hashable, Sendable {
    /// Il Message-ID, normalizzato (minuscolo, tra < >).
    public var id: String
    public var accountID: String
    public var subject: String
    public var sentAt: Date
    public var recipients: [String]
    public var askedRead: Bool
    public var askedDelivery: Bool
    public var events: [ReceiptEvent] = []

    public init(id: String, accountID: String, subject: String, sentAt: Date, recipients: [String], askedRead: Bool, askedDelivery: Bool) {
        self.id = ReceiptParser.normalize(id); self.accountID = accountID; self.subject = subject; self.sentAt = sentAt
        self.recipients = recipients.map { $0.lowercased() }; self.askedRead = askedRead; self.askedDelivery = askedDelivery
    }

    /// Lo stato più significativo per un destinatario (nil = nessuna ricevuta ancora).
    public func status(of recipient: String) -> ReceiptEvent? {
        events.filter { $0.recipient == recipient.lowercased() }
            .max { $0.kind.rank != $1.kind.rank ? $0.kind.rank < $1.kind.rank : $0.date < $1.date }
    }

    /// Lo stato complessivo: il più "indietro" tra i destinatari (letto solo se l'hanno letto tutti).
    public var overall: ReceiptKind? {
        let states = recipients.map { status(of: $0)?.kind }
        if states.contains(where: { $0 == .failed }) { return .failed }
        if states.contains(where: { $0 == nil }) { return states.contains(where: { $0 != nil }) ? .delivered : nil }
        return states.compactMap { $0 }.min { $0.rank < $1.rank }
    }

    public var readCount: Int { recipients.filter { status(of: $0)?.kind == .read }.count }
}

public enum ReceiptParser {
    public static func normalize(_ messageID: String) -> String {
        let t = messageID.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "<>")).lowercased()
        return t.isEmpty ? "" : "<\(t)>"
    }

    /// Indizi per decidere se vale la pena scaricare un messaggio per vedere se è una ricevuta.
    public static func mightBeReceipt(subject: String, from: String) -> Bool {
        let f = from.lowercased()
        if f.contains("mailer-daemon") || f.contains("postmaster") || f.contains("mail delivery") { return true }
        let s = subject.lowercased()
        let words = ["letto", "lettura", "read:", "read receipt", "return receipt", "displayed", "visualizzat", "consegn", "deliver",
                     "recapit", "notifica", "notification", "ricevuta", "receipt", "undeliver", "status", "relayed", "delayed", "ritard"]
        return words.contains { s.contains($0) }
    }

    /// Campi "Nome: valore" (con righe di continuazione), divisi in blocchi separati da righe vuote.
    static func fieldBlocks(_ data: Data) -> [[String: String]] {
        let text = String(decoding: data, as: UTF8.self).replacingOccurrences(of: "\r\n", with: "\n")
        var blocks: [[String: String]] = []
        var current: [String: String] = [:]
        var lastKey: String?
        for line in text.components(separatedBy: "\n") {
            if line.trimmingCharacters(in: .whitespaces).isEmpty {
                if !current.isEmpty { blocks.append(current); current = [:] }
                lastKey = nil
                continue
            }
            if let first = line.first, first == " " || first == "\t", let k = lastKey {
                current[k, default: ""] += " " + line.trimmingCharacters(in: .whitespaces)
                continue
            }
            guard let colon = line.firstIndex(of: ":") else { continue }
            let key = line[..<colon].trimmingCharacters(in: .whitespaces).lowercased()
            current[key] = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
            lastKey = key
        }
        if !current.isEmpty { blocks.append(current) }
        return blocks
    }

    /// "rfc822; Anna <anna@x.it>" → "anna@x.it"
    static func address(_ field: String?) -> String? {
        guard var v = field, !v.isEmpty else { return nil }
        if let semi = v.firstIndex(of: ";") { v = String(v[v.index(after: semi)...]) }
        v = v.trimmingCharacters(in: .whitespaces)
        if let lt = v.firstIndex(of: "<"), let gt = v.lastIndex(of: ">"), lt < gt { v = String(v[v.index(after: lt)..<gt]) }
        v = v.trimmingCharacters(in: .whitespaces).lowercased()
        return v.contains("@") ? v : nil
    }

    private static func flatten(_ part: MIMEPart) -> [MIMEPart] { [part] + part.children.flatMap(flatten) }

    /// Le ricevute contenute in un messaggio (vuoto se non è una ricevuta).
    public static func parse(_ raw: Data) -> [ReceiptReport] {
        let root = MIMEPart.parse(raw)
        let parts = flatten(root)
        guard let report = parts.first(where: { $0.type == "multipart/report" }) else { return [] }
        let reportType = (report.params["report-type"] ?? "").lowercased()
        let date = MIMECoding.parseDate(root.headers["Date"]) ?? Date()

        // Il messaggio originale: dalle intestazioni allegate al report o dai riferimenti.
        var original = ""
        for p in parts where p.type == "text/rfc822-headers" || p.type == "message/rfc822" || p.type == "message/rfc822-headers" {
            let head = MIMEPart.splitHeaderBody(p.body).0
            let headers = MIMEHeaders(data: head.isEmpty ? p.body : head)
            if let id = headers["Message-ID"], !id.isEmpty { original = id; break }
        }
        let inReplyTo = root.headers["In-Reply-To"] ?? ""
        let fallback = inReplyTo.isEmpty ? (root.headers["References"] ?? "").split(separator: " ").last.map(String.init) ?? "" : inReplyTo

        var out: [ReceiptReport] = []
        if let part = parts.first(where: { $0.type == "message/disposition-notification" }), reportType.isEmpty || reportType.contains("disposition") {
            let fields = fieldBlocks(part.body).reduce(into: [String: String]()) { acc, block in acc.merge(block) { a, _ in a } }
            let id = normalize(fields["original-message-id"] ?? (original.isEmpty ? fallback : original))
            let who = address(fields["final-recipient"]) ?? address(fields["original-recipient"])
                ?? MIMECoding.parseAddresses(root.headers["From"]).first?.email.lowercased()
            let disposition = (fields["disposition"] ?? "").lowercased()
            let kind: ReceiptKind? = disposition.contains("displayed") ? .read
                : disposition.contains("deleted") ? .deleted
                : (disposition.contains("processed") || disposition.contains("dispatched")) ? .delivered : nil
            if let kind, let who, !id.isEmpty { out.append(ReceiptReport(originalMessageID: id, recipient: who, kind: kind, date: date)) }
        } else if let part = parts.first(where: { $0.type == "message/delivery-status" }) {
            let blocks = fieldBlocks(part.body)
            let envelope = blocks.first?["original-envelope-id"] ?? ""
            let id = normalize(!original.isEmpty ? original : (!fallback.isEmpty ? fallback : envelope))
            guard !id.isEmpty else { return [] }
            for block in blocks {
                guard let action = block["action"]?.lowercased(),
                      let who = address(block["final-recipient"]) ?? address(block["original-recipient"]) else { continue }
                let kind: ReceiptKind? = action.hasPrefix("delivered") || action.hasPrefix("relayed") || action.hasPrefix("expanded") ? .delivered
                    : action.hasPrefix("failed") ? .failed : action.hasPrefix("delayed") ? .delayed : nil
                if let kind { out.append(ReceiptReport(originalMessageID: id, recipient: who, kind: kind, date: date)) }
            }
        }
        return out
    }
}
