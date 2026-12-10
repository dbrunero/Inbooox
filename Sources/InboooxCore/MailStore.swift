import Foundation
import CryptoKit

/// Archivio locale: account, cartelle, intestazioni dei messaggi, eventi e contatti.
public final class MailStore: @unchecked Sendable {
    public let directory: URL
    private let db: SQLiteDB
    private let encoder = JSONEncoder()
    private let decoder = JSONDecoder()

    public init(directory: URL) throws {
        self.directory = directory
        try FileManager.default.createDirectory(at: directory.appendingPathComponent("cache"), withIntermediateDirectories: true)
        db = try SQLiteDB(path: directory.appendingPathComponent("inbooox.sqlite").path)
        try db.execute("CREATE TABLE IF NOT EXISTS accounts (id TEXT PRIMARY KEY, json TEXT NOT NULL, position INTEGER NOT NULL DEFAULT 0)")
        try db.execute("""
            CREATE TABLE IF NOT EXISTS folders (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, path TEXT NOT NULL, name TEXT NOT NULL,
            role TEXT NOT NULL, unread INTEGER NOT NULL DEFAULT 0, total INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL DEFAULT 0)
            """)
        try db.execute("""
            CREATE TABLE IF NOT EXISTS messages (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, folder_id TEXT NOT NULL, remote_id TEXT NOT NULL,
            remote_key TEXT NOT NULL, message_id TEXT NOT NULL, subject TEXT NOT NULL, from_name TEXT NOT NULL, from_email TEXT NOT NULL,
            to_json TEXT NOT NULL, cc_json TEXT NOT NULL, date REAL NOT NULL, flags INTEGER NOT NULL, snippet TEXT NOT NULL DEFAULT '',
            has_attachments INTEGER NOT NULL DEFAULT 0, size INTEGER NOT NULL DEFAULT 0, is_bulk INTEGER NOT NULL DEFAULT 0, body_text TEXT)
            """)
        try db.execute("CREATE INDEX IF NOT EXISTS messages_folder_date ON messages (folder_id, date DESC)")
        try db.execute("""
            CREATE TABLE IF NOT EXISTS events (id TEXT PRIMARY KEY, title TEXT NOT NULL, start REAL NOT NULL, end REAL NOT NULL,
            all_day INTEGER NOT NULL, location TEXT NOT NULL, notes TEXT NOT NULL, color INTEGER NOT NULL DEFAULT 0)
            """)
        try db.execute("""
            CREATE TABLE IF NOT EXISTS contacts (id TEXT PRIMARY KEY, name TEXT NOT NULL, email TEXT NOT NULL, phone TEXT NOT NULL,
            company TEXT NOT NULL, notes TEXT NOT NULL, is_auto INTEGER NOT NULL DEFAULT 0, use_count INTEGER NOT NULL DEFAULT 0)
            """)
        try db.execute("CREATE INDEX IF NOT EXISTS contacts_email ON contacts (email)")
        try db.execute("CREATE TABLE IF NOT EXISTS spaces (id TEXT PRIMARY KEY, name TEXT NOT NULL, color INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL DEFAULT 0)")
        try db.execute("""
            CREATE TABLE IF NOT EXISTS space_messages (id TEXT PRIMARY KEY, space_id TEXT NOT NULL, sha TEXT NOT NULL, message_id TEXT NOT NULL,
            subject TEXT NOT NULL, from_name TEXT NOT NULL, from_email TEXT NOT NULL, to_json TEXT NOT NULL, date REAL NOT NULL,
            snippet TEXT NOT NULL, has_attachments INTEGER NOT NULL, size INTEGER NOT NULL, flags INTEGER NOT NULL DEFAULT 1, body_text TEXT NOT NULL DEFAULT '')
            """)
        try db.execute("CREATE TABLE IF NOT EXISTS rules (id TEXT PRIMARY KEY, json TEXT NOT NULL, position INTEGER NOT NULL DEFAULT 0)")
        try db.execute("""
            CREATE TABLE IF NOT EXISTS signatures (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, name TEXT NOT NULL, body TEXT NOT NULL,
            is_default INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL DEFAULT 0)
            """)
        try db.execute("""
            CREATE TABLE IF NOT EXISTS tracked (message_id TEXT PRIMARY KEY, account_id TEXT NOT NULL, subject TEXT NOT NULL, sent_at REAL NOT NULL,
            recipients TEXT NOT NULL, ask_read INTEGER NOT NULL, ask_delivery INTEGER NOT NULL)
            """)
        try db.execute("""
            CREATE TABLE IF NOT EXISTS receipt_events (message_id TEXT NOT NULL, recipient TEXT NOT NULL, kind TEXT NOT NULL, date REAL NOT NULL,
            PRIMARY KEY (message_id, recipient, kind))
            """)
        try db.execute("CREATE TABLE IF NOT EXISTS receipt_sources (id TEXT PRIMARY KEY)")
        // Firme HTML (aggiunte dopo): la colonna c'è già nei database nuovi o aggiornati.
        if !((try? db.query("PRAGMA table_info(signatures)")) ?? []).contains(where: { $0["name"].string == "html" }) {
            try db.execute("ALTER TABLE signatures ADD COLUMN html TEXT NOT NULL DEFAULT ''")
        }
        try FileManager.default.createDirectory(at: directory.appendingPathComponent("spaces"), withIntermediateDirectories: true)
    }

    // MARK: Ricevute

    /// Ricorda un messaggio inviato con richiesta di ricevuta, per collegarci le ricevute che arriveranno.
    public func track(_ m: TrackedMessage) {
        let json = String(decoding: (try? JSONEncoder().encode(m.recipients)) ?? Data("[]".utf8), as: UTF8.self)
        try? db.execute("INSERT OR REPLACE INTO tracked (message_id, account_id, subject, sent_at, recipients, ask_read, ask_delivery) VALUES (?, ?, ?, ?, ?, ?, ?)",
                        [.text(m.id), .text(m.accountID), .text(m.subject), SQLValue(m.sentAt), .text(json), SQLValue(m.askedRead ? 1 : 0), SQLValue(m.askedDelivery ? 1 : 0)])
    }

    public func trackedMessages() -> [TrackedMessage] {
        var events: [String: [ReceiptEvent]] = [:]
        for r in (try? db.query("SELECT * FROM receipt_events")) ?? [] {
            guard let kind = ReceiptKind(rawValue: r["kind"].string) else { continue }
            events[r["message_id"].string, default: []].append(ReceiptEvent(recipient: r["recipient"].string, kind: kind, date: r["date"].date))
        }
        return ((try? db.query("SELECT * FROM tracked ORDER BY sent_at DESC")) ?? []).map { r in
            let recipients = (try? JSONDecoder().decode([String].self, from: Data(r["recipients"].string.utf8))) ?? []
            var m = TrackedMessage(id: r["message_id"].string, accountID: r["account_id"].string, subject: r["subject"].string, sentAt: r["sent_at"].date,
                                   recipients: recipients, askedRead: r["ask_read"].int == 1, askedDelivery: r["ask_delivery"].int == 1)
            m.events = events[m.id] ?? []
            return m
        }
    }

    public func deleteTracked(id: String) {
        try? db.execute("DELETE FROM tracked WHERE message_id = ?", [.text(id)])
        try? db.execute("DELETE FROM receipt_events WHERE message_id = ?", [.text(id)])
    }

    /// Registra una ricevuta se riguarda un messaggio tracciato. Restituisce `true` se è una novità.
    @discardableResult
    public func record(_ report: ReceiptReport) -> Bool {
        guard ((try? db.query("SELECT 1 FROM tracked WHERE message_id = ?", [.text(report.originalMessageID)])) ?? []).count > 0 else { return false }
        let before = ((try? db.query("SELECT 1 FROM receipt_events WHERE message_id = ? AND recipient = ? AND kind = ?",
                                     [.text(report.originalMessageID), .text(report.recipient), .text(report.kind.rawValue)])) ?? []).count
        guard before == 0 else { return false }
        try? db.execute("INSERT INTO receipt_events (message_id, recipient, kind, date) VALUES (?, ?, ?, ?)",
                        [.text(report.originalMessageID), .text(report.recipient), .text(report.kind.rawValue), SQLValue(report.date)])
        return true
    }

    public func isReceiptSourceChecked(_ id: String) -> Bool {
        ((try? db.query("SELECT 1 FROM receipt_sources WHERE id = ?", [.text(id)])) ?? []).count > 0
    }

    public func markReceiptSourceChecked(_ id: String) { try? db.execute("INSERT OR IGNORE INTO receipt_sources (id) VALUES (?)", [.text(id)]) }

    // MARK: Spazi

    public func spaces() -> [MailSpace] {
        ((try? db.query("SELECT * FROM spaces ORDER BY position, rowid")) ?? [])
            .map { MailSpace(id: $0["id"].string, name: $0["name"].string, colorIndex: $0["color"].int) }
    }

    public func save(space: MailSpace) {
        try? db.execute("INSERT INTO spaces (id, name, color, position) VALUES (?, ?, ?, (SELECT COALESCE(MAX(position), 0) + 1 FROM spaces)) ON CONFLICT(id) DO UPDATE SET name = excluded.name, color = excluded.color",
                        [.text(space.id), .text(space.name), SQLValue(space.colorIndex)])
    }

    private func spaceFile(_ sha: String) -> URL { directory.appendingPathComponent("spaces").appendingPathComponent(sha + ".eml") }

    private func removeOrphanSpaceFiles(_ shas: [String]) {
        for sha in shas where ((try? db.query("SELECT 1 FROM space_messages WHERE sha = ? LIMIT 1", [.text(sha)])) ?? []).isEmpty {
            try? FileManager.default.removeItem(at: spaceFile(sha))
        }
    }

    public func deleteSpace(id: String) {
        let shas = ((try? db.query("SELECT sha FROM space_messages WHERE space_id = ?", [.text(id)])) ?? []).map { $0["sha"].string }
        try? db.execute("DELETE FROM space_messages WHERE space_id = ?", [.text(id)])
        try? db.execute("DELETE FROM spaces WHERE id = ?", [.text(id)])
        removeOrphanSpaceFiles(shas)
    }

    public func spaceCounts() -> [String: Int] {
        var out: [String: Int] = [:]
        for r in (try? db.query("SELECT space_id, COUNT(*) AS n FROM space_messages GROUP BY space_id")) ?? [] { out[r["space_id"].string] = r["n"].int }
        return out
    }

    /// Salva nello spazio una copia locale del messaggio. Restituisce `false` se c'era già.
    @discardableResult
    public func addToSpace(_ spaceID: String, raw: Data) -> Bool {
        let sha = SHA256.hash(data: raw).map { String(format: "%02x", $0) }.joined()
        let id = spaceID + "|" + sha
        if !((try? db.query("SELECT 1 FROM space_messages WHERE id = ?", [.text(id)])) ?? []).isEmpty { return false }
        try? raw.write(to: spaceFile(sha), options: .atomic)
        let p = ParsedMessage(raw: raw)
        try? db.execute("INSERT INTO space_messages (id, space_id, sha, message_id, subject, from_name, from_email, to_json, date, snippet, has_attachments, size, flags, body_text) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 1, ?)",
                        [.text(id), .text(spaceID), .text(sha), .text(p.messageID), .text(p.subject), .text(p.from.name), .text(p.from.email),
                         .text(json(p.to)), SQLValue(p.date ?? Date()), .text(p.snippet), SQLValue(p.hasRealAttachments), SQLValue(raw.count),
                         .text(String(p.plainText.prefix(20000)))])
        return true
    }

    public func spaceMessages(_ spaceID: String, search: String = "") -> [MessageSummary] {
        var sql = "SELECT * FROM space_messages WHERE space_id = ?"
        var params: [SQLValue] = [.text(spaceID)]
        if !search.isEmpty {
            let like = SQLValue.text("%" + search.replacingOccurrences(of: "%", with: "") + "%")
            sql += " AND (subject LIKE ? OR from_name LIKE ? OR from_email LIKE ? OR body_text LIKE ?)"
            params += [like, like, like, like]
        }
        return ((try? db.query(sql + " ORDER BY date DESC", params)) ?? []).map { r in
            let to = (try? decoder.decode([MailAddress].self, from: Data(r["to_json"].string.utf8))) ?? []
            return MessageSummary(accountID: "space", folderID: "space|" + spaceID, remoteID: r["sha"].string, remoteKey: "space|" + r["sha"].string,
                                  messageID: r["message_id"].string, subject: r["subject"].string,
                                  from: MailAddress(name: r["from_name"].string, email: r["from_email"].string), to: to, cc: [],
                                  date: r["date"].date, flags: MessageFlags(rawValue: r["flags"].int), snippet: r["snippet"].string,
                                  hasAttachments: r["has_attachments"].bool, size: r["size"].int)
        }
    }

    public func spaceRaw(sha: String) -> Data? { try? Data(contentsOf: spaceFile(sha)) }

    public func removeFromSpace(_ spaceID: String, shas: [String]) {
        for sha in shas { try? db.execute("DELETE FROM space_messages WHERE id = ?", [.text(spaceID + "|" + sha)]) }
        removeOrphanSpaceFiles(shas)
    }

    public func setSpaceFlags(_ spaceID: String, sha: String, flags: MessageFlags) {
        try? db.execute("UPDATE space_messages SET flags = ? WHERE id = ?", [SQLValue(flags.rawValue), .text(spaceID + "|" + sha)])
    }

    // MARK: Firme

    public func signatures() -> [MailSignature] {
        ((try? db.query("SELECT * FROM signatures ORDER BY position, rowid")) ?? []).map {
            MailSignature(id: $0["id"].string, accountID: $0["account_id"].string, name: $0["name"].string, text: $0["body"].string, html: $0["html"].string)
        }
    }

    public func save(signature: MailSignature) {
        try? db.execute("""
            INSERT INTO signatures (id, account_id, name, body, html, position) VALUES (?, ?, ?, ?, ?, (SELECT COALESCE(MAX(position), 0) + 1 FROM signatures))
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, body = excluded.body, html = excluded.html
            """, [.text(signature.id), .text(signature.accountID), .text(signature.name), .text(signature.text), .text(signature.html)])
    }

    public func deleteSignature(id: String) { try? db.execute("DELETE FROM signatures WHERE id = ?", [.text(id)]) }

    /// Firma predefinita per ogni casella: identificativo della casella → identificativo della firma.
    public func defaultSignatures() -> [String: String] {
        var out: [String: String] = [:]
        for r in (try? db.query("SELECT account_id, id FROM signatures WHERE is_default = 1")) ?? [] { out[r["account_id"].string] = r["id"].string }
        return out
    }

    /// `nil` = nessuna firma predefinita per quella casella.
    public func setDefaultSignature(accountID: String, signatureID: String?) {
        try? db.execute("UPDATE signatures SET is_default = CASE WHEN id = ? THEN 1 ELSE 0 END WHERE account_id = ?",
                        [.text(signatureID ?? ""), .text(accountID)])
    }

    // MARK: Regole

    public func rules() -> [MailRule] {
        ((try? db.query("SELECT json FROM rules ORDER BY position, rowid")) ?? [])
            .compactMap { try? decoder.decode(MailRule.self, from: Data($0["json"].string.utf8)) }
    }

    public func save(rule: MailRule) {
        try? db.execute("INSERT INTO rules (id, json, position) VALUES (?, ?, (SELECT COALESCE(MAX(position), 0) + 1 FROM rules)) ON CONFLICT(id) DO UPDATE SET json = excluded.json",
                        [.text(rule.id), .text(json(rule))])
    }

    public func deleteRule(id: String) { try? db.execute("DELETE FROM rules WHERE id = ?", [.text(id)]) }

    private func json<T: Encodable>(_ v: T) -> String { (try? String(data: encoder.encode(v), encoding: .utf8)) ?? "[]" }

    // MARK: Account

    public func accounts() -> [Account] {
        ((try? db.query("SELECT json FROM accounts ORDER BY position, rowid")) ?? [])
            .compactMap { try? decoder.decode(Account.self, from: Data($0["json"].string.utf8)) }
    }

    public func save(account: Account) {
        try? db.execute("INSERT INTO accounts (id, json, position) VALUES (?, ?, (SELECT COALESCE(MAX(position), 0) + 1 FROM accounts)) ON CONFLICT(id) DO UPDATE SET json = excluded.json",
                        [.text(account.id), .text(json(account))])
    }

    public func deleteAccount(id: String) {
        for sql in ["DELETE FROM messages WHERE account_id = ?", "DELETE FROM folders WHERE account_id = ?", "DELETE FROM signatures WHERE account_id = ?", "DELETE FROM accounts WHERE id = ?"] {
            try? db.execute(sql, [.text(id)])
        }
    }

    // MARK: Cartelle

    private func folder(_ r: SQLRow) -> MailFolder {
        MailFolder(accountID: r["account_id"].string, path: r["path"].string, name: r["name"].string,
                   role: FolderRole(rawValue: r["role"].string) ?? .other, unread: r["unread"].int, total: r["total"].int)
    }

    public func folders() -> [MailFolder] {
        ((try? db.query("SELECT * FROM folders ORDER BY position")) ?? []).map(folder)
    }

    public func replaceFolders(accountID: String, _ folders: [MailFolder]) {
        try? db.transaction {
            let keep = Set(folders.map(\.id))
            for row in try db.query("SELECT id FROM folders WHERE account_id = ?", [.text(accountID)]) where !keep.contains(row["id"].string) {
                try db.execute("DELETE FROM messages WHERE folder_id = ?", [row["id"]])
                try db.execute("DELETE FROM folders WHERE id = ?", [row["id"]])
            }
            for (i, f) in folders.enumerated() {
                try db.execute("""
                    INSERT INTO folders (id, account_id, path, name, role, unread, total, position) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT(id) DO UPDATE SET name = excluded.name, role = excluded.role, unread = excluded.unread, total = excluded.total, position = excluded.position
                    """, [.text(f.id), .text(f.accountID), .text(f.path), .text(f.name), .text(f.role.rawValue), SQLValue(f.unread), SQLValue(f.total), SQLValue(i)])
            }
        }
    }

    public func adjustUnread(folderID: String, by delta: Int) {
        try? db.execute("UPDATE folders SET unread = MAX(0, unread + ?) WHERE id = ?", [SQLValue(delta), .text(folderID)])
    }

    // MARK: Messaggi

    private func summary(_ r: SQLRow) -> MessageSummary {
        let to = (try? decoder.decode([MailAddress].self, from: Data(r["to_json"].string.utf8))) ?? []
        let cc = (try? decoder.decode([MailAddress].self, from: Data(r["cc_json"].string.utf8))) ?? []
        return MessageSummary(accountID: r["account_id"].string, folderID: r["folder_id"].string, remoteID: r["remote_id"].string,
                              remoteKey: r["remote_key"].string, messageID: r["message_id"].string, subject: r["subject"].string,
                              from: MailAddress(name: r["from_name"].string, email: r["from_email"].string), to: to, cc: cc,
                              date: r["date"].date, flags: MessageFlags(rawValue: r["flags"].int), snippet: r["snippet"].string,
                              hasAttachments: r["has_attachments"].bool, size: r["size"].int, isBulk: r["is_bulk"].bool)
    }

    /// Sostituisce il contenuto locale di una cartella con ciò che il server ha appena restituito.
    public func replaceMessages(folderID: String, with messages: [MessageSummary]) {
        try? db.transaction {
            let keep = Set(messages.map(\.id))
            for row in try db.query("SELECT id FROM messages WHERE folder_id = ?", [.text(folderID)]) where !keep.contains(row["id"].string) {
                try db.execute("DELETE FROM messages WHERE id = ?", [row["id"]])
            }
            for m in messages {
                try db.execute("""
                    INSERT INTO messages (id, account_id, folder_id, remote_id, remote_key, message_id, subject, from_name, from_email, to_json, cc_json,
                    date, flags, snippet, has_attachments, size, is_bulk) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT(id) DO UPDATE SET flags = excluded.flags, subject = excluded.subject, date = excluded.date, is_bulk = excluded.is_bulk,
                    snippet = CASE WHEN excluded.snippet != '' THEN excluded.snippet ELSE messages.snippet END,
                    has_attachments = MAX(messages.has_attachments, excluded.has_attachments)
                    """, [.text(m.id), .text(m.accountID), .text(m.folderID), .text(m.remoteID), .text(m.remoteKey), .text(m.messageID),
                          .text(m.subject), .text(m.from.name), .text(m.from.email), .text(json(m.to)), .text(json(m.cc)),
                          SQLValue(m.date), SQLValue(m.flags.rawValue), .text(m.snippet), SQLValue(m.hasAttachments), SQLValue(m.size), SQLValue(m.isBulk)])
            }
        }
    }

    public func messages(folderID: String) -> [MessageSummary] {
        ((try? db.query("SELECT * FROM messages WHERE folder_id = ? ORDER BY date DESC", [.text(folderID)])) ?? []).map(summary)
    }

    public func messages(role: FolderRole) -> [MessageSummary] {
        ((try? db.query("SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id WHERE f.role = ? ORDER BY m.date DESC LIMIT 3000",
                        [.text(role.rawValue)])) ?? []).map(summary)
    }

    /// Messaggi con (o senza) un certo flag, esclusi cestino e spam.
    public func messages(withFlag flag: MessageFlags, set: Bool) -> [MessageSummary] {
        let sql = "SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id WHERE (m.flags & ?) \(set ? "!=" : "=") 0 AND f.role NOT IN ('trash', 'spam', 'drafts', 'sent') ORDER BY m.date DESC LIMIT 3000"
        var seen = Set<String>()
        return ((try? db.query(sql, [SQLValue(flag.rawValue)])) ?? []).map(summary)
            .filter { $0.messageID.isEmpty || seen.insert($0.accountID + $0.messageID).inserted }
    }

    public func search(_ text: String, folderID: String?) -> [MessageSummary] {
        let like = SQLValue.text("%" + text.replacingOccurrences(of: "%", with: "") + "%")
        var sql = "SELECT * FROM messages WHERE (subject LIKE ? OR from_name LIKE ? OR from_email LIKE ? OR snippet LIKE ? OR body_text LIKE ? OR to_json LIKE ?)"
        var params = [like, like, like, like, like, like]
        if let folderID { sql += " AND folder_id = ?"; params.append(.text(folderID)) }
        return ((try? db.query(sql + " ORDER BY date DESC LIMIT 1000", params)) ?? []).map(summary)
    }

    public func updateFlags(id: String, flags: MessageFlags) {
        try? db.execute("UPDATE messages SET flags = ? WHERE id = ?", [SQLValue(flags.rawValue), .text(id)])
    }

    public func deleteMessages(ids: [String]) {
        try? db.transaction { for id in ids { try db.execute("DELETE FROM messages WHERE id = ?", [.text(id)]) } }
    }

    public func setBody(id: String, snippet: String, bodyText: String, hasAttachments: Bool) {
        try? db.execute("UPDATE messages SET snippet = ?, body_text = ?, has_attachments = ? WHERE id = ?",
                        [.text(snippet), .text(String(bodyText.prefix(20000))), SQLValue(hasAttachments), .text(id)])
    }

    // MARK: Cache dei messaggi completi

    private func cacheURL(_ id: String) -> URL {
        let name = SHA256.hash(data: Data(id.utf8)).map { String(format: "%02x", $0) }.joined()
        return directory.appendingPathComponent("cache").appendingPathComponent(name + ".eml")
    }

    public func cachedRaw(id: String) -> Data? { try? Data(contentsOf: cacheURL(id)) }
    public func cache(raw: Data, id: String) { try? raw.write(to: cacheURL(id), options: .atomic) }

    // MARK: Calendario

    private func event(_ r: SQLRow) -> CalendarEvent {
        CalendarEvent(id: r["id"].string, title: r["title"].string, start: r["start"].date, end: r["end"].date, allDay: r["all_day"].bool,
                      location: r["location"].string, notes: r["notes"].string, colorIndex: r["color"].int)
    }

    public func events() -> [CalendarEvent] {
        ((try? db.query("SELECT * FROM events ORDER BY start")) ?? []).map(event)
    }

    public func save(event e: CalendarEvent) {
        try? db.execute("INSERT OR REPLACE INTO events (id, title, start, end, all_day, location, notes, color) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                        [.text(e.id), .text(e.title), SQLValue(e.start), SQLValue(e.end), SQLValue(e.allDay), .text(e.location), .text(e.notes), SQLValue(e.colorIndex)])
    }

    public func deleteEvent(id: String) { try? db.execute("DELETE FROM events WHERE id = ?", [.text(id)]) }

    // MARK: Contatti

    private func contact(_ r: SQLRow) -> Contact {
        Contact(id: r["id"].string, name: r["name"].string, email: r["email"].string, phone: r["phone"].string, company: r["company"].string,
                notes: r["notes"].string, isAuto: r["is_auto"].bool, useCount: r["use_count"].int)
    }

    public func contacts() -> [Contact] {
        ((try? db.query("SELECT * FROM contacts ORDER BY CASE WHEN name = '' THEN email ELSE name END COLLATE NOCASE")) ?? []).map(contact)
    }

    public func save(contact c: Contact) {
        try? db.execute("INSERT OR REPLACE INTO contacts (id, name, email, phone, company, notes, is_auto, use_count) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                        [.text(c.id), .text(c.name), .text(c.email), .text(c.phone), .text(c.company), .text(c.notes), SQLValue(c.isAuto), SQLValue(c.useCount)])
    }

    public func deleteContact(id: String) { try? db.execute("DELETE FROM contacts WHERE id = ?", [.text(id)]) }

    /// Ricorda gli indirizzi incontrati nella posta, per il completamento automatico.
    public func harvest(_ addresses: [MailAddress]) {
        try? db.transaction {
            for a in addresses where a.email.contains("@") {
                let email = a.email.lowercased()
                if let existing = try db.query("SELECT id, name FROM contacts WHERE email = ? COLLATE NOCASE LIMIT 1", [.text(email)]).first {
                    try db.execute("UPDATE contacts SET use_count = use_count + 1, name = CASE WHEN name = '' THEN ? ELSE name END WHERE id = ?",
                                   [.text(a.name), existing["id"]])
                } else {
                    try db.execute("INSERT INTO contacts (id, name, email, phone, company, notes, is_auto, use_count) VALUES (?, ?, ?, '', '', '', 1, 1)",
                                   [.text(UUID().uuidString), .text(a.name), .text(email)])
                }
            }
        }
    }

    public func suggestContacts(_ prefix: String, limit: Int = 6) -> [Contact] {
        let like = SQLValue.text("%" + prefix.replacingOccurrences(of: "%", with: "") + "%")
        return ((try? db.query("SELECT * FROM contacts WHERE name LIKE ? OR email LIKE ? ORDER BY is_auto, use_count DESC LIMIT ?",
                               [like, like, SQLValue(limit)])) ?? []).map(contact)
    }
}
