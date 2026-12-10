import Foundation

// MARK: - Analisi delle risposte

public enum IMAPValue: Equatable, Sendable {
    case atom(String)
    case string(Data)
    case list([IMAPValue])

    public var text: String? {
        switch self {
        case .atom(let s): return s
        case .string(let d): return String(decoding: d, as: UTF8.self)
        case .list: return nil
        }
    }
    public var data: Data? {
        switch self {
        case .atom(let s): return Data(s.utf8)
        case .string(let d): return d
        case .list: return nil
        }
    }
    public var list: [IMAPValue]? { if case .list(let l) = self { return l } else { return nil } }
}

public enum IMAPChunk: Sendable { case text(String), literal(Data) }

public enum IMAPTokenizer {
    public static func tokenize(_ chunks: [IMAPChunk]) -> [IMAPValue] {
        var stack: [[IMAPValue]] = [[]]
        for chunk in chunks {
            switch chunk {
            case .literal(let d):
                stack[stack.count - 1].append(.string(d))
            case .text(let s):
                let b = Array(s.utf8)
                var i = 0
                while i < b.count {
                    let c = b[i]
                    if c == 32 { i += 1; continue }
                    if c == 40 { stack.append([]); i += 1; continue }
                    if c == 41 {
                        if stack.count > 1 { let l = stack.removeLast(); stack[stack.count - 1].append(.list(l)) }
                        i += 1; continue
                    }
                    if c == 34 {
                        i += 1
                        var out = [UInt8]()
                        while i < b.count, b[i] != 34 {
                            if b[i] == 92, i + 1 < b.count { i += 1 }
                            out.append(b[i]); i += 1
                        }
                        i += 1
                        stack[stack.count - 1].append(.string(Data(out)))
                        continue
                    }
                    let start = i
                    var depth = 0
                    while i < b.count {
                        let ch = b[i]
                        if ch == 91 { depth += 1 }
                        else if ch == 93 { depth = max(0, depth - 1) }
                        else if depth == 0 && (ch == 32 || ch == 40 || ch == 41) { break }
                        i += 1
                    }
                    stack[stack.count - 1].append(.atom(String(decoding: b[start..<i], as: UTF8.self)))
                }
            }
        }
        while stack.count > 1 { let l = stack.removeLast(); stack[stack.count - 1].append(.list(l)) }
        return stack[0]
    }
}

/// Nomi di casella in UTF-7 modificato (RFC 3501 §5.1.3).
public enum IMAPUTF7 {
    public static func decode(_ s: String) -> String {
        guard s.contains("&") else { return s }
        var out = ""
        var rest = Substring(s)
        while let amp = rest.firstIndex(of: "&") {
            out += rest[..<amp]
            let after = rest[rest.index(after: amp)...]
            guard let dash = after.firstIndex(of: "-") else { out += rest[amp...]; return out }
            let payload = after[..<dash]
            if payload.isEmpty { out += "&" }
            else {
                var b64 = payload.replacingOccurrences(of: ",", with: "/")
                while b64.count % 4 != 0 { b64 += "=" }
                if let d = Data(base64Encoded: b64), let decoded = String(data: d, encoding: .utf16BigEndian) { out += decoded }
                else { out += "&" + payload + "-" }
            }
            rest = after[after.index(after: dash)...]
        }
        return out + rest
    }

    public static func encode(_ s: String) -> String {
        var out = ""
        var pending = ""
        func flush() {
            guard !pending.isEmpty, let d = pending.data(using: .utf16BigEndian) else { return }
            let b64 = d.base64EncodedString().replacingOccurrences(of: "=", with: "").replacingOccurrences(of: "/", with: ",")
            out += "&" + b64 + "-"
            pending = ""
        }
        for ch in s {
            if let ascii = ch.asciiValue, ascii >= 0x20, ascii <= 0x7e {
                flush()
                out += ch == "&" ? "&-" : String(ch)
            } else {
                pending.append(ch)
            }
        }
        flush()
        return out
    }
}

public struct IMAPResponse: Sendable {
    public var raw: String
    public var values: [IMAPValue]
}

public struct IMAPMailbox: Sendable {
    public var path: String
    public var delimiter: String
    public var flags: [String]
    public var messages: Int
    public var unseen: Int
}

public struct IMAPMessageMeta: Sendable {
    public var uid: UInt32 = 0
    public var flags: [String] = []
    public var internalDate: Date?
    public var size: Int = 0
    public var body: Data?
}

struct IMAPSelectInfo { var exists: Int; var uidValidity: UInt32 }

// MARK: - Connessione

/// Una connessione IMAP. I comandi sono serializzati: uno alla volta.
public actor IMAPConnection {
    private let host: String
    private let port: Int
    private let security: ConnectionSecurity
    private let username: String
    private let password: @Sendable () -> String?
    private var stream: StreamConnection?
    private var tagCounter = 0
    private var selected: (path: String, info: IMAPSelectInfo)?
    private var capabilities: Set<String> = []
    private var locked = false
    private var waiters: [CheckedContinuation<Void, Never>] = []

    public init(host: String, port: Int, security: ConnectionSecurity, username: String, password: @escaping @Sendable () -> String?) {
        self.host = host; self.port = port; self.security = security
        self.username = username; self.password = password
    }

    private func acquire() async {
        if !locked { locked = true; return }
        await withCheckedContinuation { waiters.append($0) }
    }

    private func release() {
        if waiters.isEmpty { locked = false } else { waiters.removeFirst().resume() }
    }

    private func perform<T>(_ body: () async throws -> T) async throws -> T {
        await acquire()
        defer { release() }
        do {
            try await connectIfNeeded()
            return try await body()
        } catch is StreamError {
            disconnect()
            try await connectIfNeeded()
            return try await body()
        }
    }

    public func disconnect() {
        stream?.close()
        stream = nil
        selected = nil
    }

    private func connectIfNeeded() async throws {
        if stream != nil { return }
        guard let pw = password(), !pw.isEmpty else {
            throw MailError("Password mancante per \(username). Inseriscila in Impostazioni › Account.")
        }
        stream = StreamConnection(host: host, port: port, security: security)
        selected = nil
        do {
            _ = try await readResponse()
            if security == .starttls {
                try await command("STARTTLS")
                stream?.startTLS()
            }
            do { try await command("LOGIN \(Self.quote(username)) \(Self.quote(pw))") }
            catch let e as MailError { throw MailError("Accesso IMAP rifiutato da \(host): \(e.message)") }
            let caps = try await command("CAPABILITY")
            capabilities = Set(caps.flatMap { $0.values.compactMap { $0.text?.uppercased() } })
        } catch {
            disconnect()
            throw error
        }
    }

    static func quote(_ s: String) -> String {
        "\"" + s.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\""
    }

    private static let literalSuffix = try! NSRegularExpression(pattern: "\\{(\\d+)\\+?\\}$")

    private func readResponse() async throws -> IMAPResponse {
        guard let stream else { throw StreamError(message: "Non connesso") }
        var chunks: [IMAPChunk] = []
        var raw = ""
        while true {
            let line = String(decoding: try await stream.readLine(), as: UTF8.self)
            let ns = line as NSString
            if let m = Self.literalSuffix.firstMatch(in: line, range: NSRange(location: 0, length: ns.length)),
               let n = Int(ns.substring(with: m.range(at: 1))) {
                let text = ns.substring(to: m.range.location)
                chunks.append(.text(text))
                raw += text
                chunks.append(.literal(try await stream.read(count: n)))
                continue
            }
            chunks.append(.text(line))
            raw += line
            break
        }
        return IMAPResponse(raw: raw, values: IMAPTokenizer.tokenize(chunks))
    }

    @discardableResult
    private func command(_ text: String, literal: Data? = nil) async throws -> [IMAPResponse] {
        guard let stream else { throw StreamError(message: "Non connesso") }
        tagCounter += 1
        let tag = "A\(tagCounter)"
        try await stream.write(Data("\(tag) \(text)\r\n".utf8))
        var untagged: [IMAPResponse] = []
        var pending = literal
        while true {
            let r = try await readResponse()
            if r.raw.hasPrefix("+") {
                if let lit = pending {
                    try await stream.write(lit + Data("\r\n".utf8))
                    pending = nil
                }
                continue
            }
            if r.raw.hasPrefix(tag + " ") {
                let rest = String(r.raw.dropFirst(tag.count + 1))
                if rest.uppercased().hasPrefix("OK") { return untagged }
                throw MailError(rest)
            }
            untagged.append(r)
        }
    }

    private func select(_ path: String) async throws -> IMAPSelectInfo {
        if let s = selected, s.path == path { return s.info }
        selected = nil
        let responses = try await command("SELECT \(Self.quote(path))")
        var info = IMAPSelectInfo(exists: 0, uidValidity: 0)
        for r in responses {
            if r.values.count >= 3, r.values[2].text?.uppercased() == "EXISTS", let n = Int(r.values[1].text ?? "") { info.exists = n }
            if let range = r.raw.range(of: "[UIDVALIDITY ") {
                info.uidValidity = UInt32(r.raw[range.upperBound...].prefix { $0.isNumber }) ?? 0
            }
        }
        selected = (path, info)
        return info
    }

    static func uidSet(_ uids: [UInt32]) -> String {
        let sorted = Array(Set(uids)).sorted()
        var parts: [String] = []
        var i = 0
        while i < sorted.count {
            var j = i
            while j + 1 < sorted.count, sorted[j + 1] == sorted[j] + 1 { j += 1 }
            parts.append(i == j ? "\(sorted[i])" : "\(sorted[i]):\(sorted[j])")
            i = j + 1
        }
        return parts.joined(separator: ",")
    }

    private static let internalDateFormatter: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "d-MMM-yyyy HH:mm:ss Z"
        return f
    }()

    static func parseFetch(_ responses: [IMAPResponse]) -> [IMAPMessageMeta] {
        var result: [IMAPMessageMeta] = []
        for r in responses where r.values.count >= 4 && r.values[2].text?.uppercased() == "FETCH" {
            guard let items = r.values[3].list else { continue }
            var meta = IMAPMessageMeta()
            var i = 0
            while i + 1 < items.count {
                let key = items[i].text?.uppercased() ?? ""
                let value = items[i + 1]
                i += 2
                if key == "UID" { meta.uid = UInt32(value.text ?? "") ?? 0 }
                else if key == "FLAGS" { meta.flags = (value.list ?? []).compactMap { $0.text } }
                else if key == "INTERNALDATE" { meta.internalDate = internalDateFormatter.date(from: (value.text ?? "").trimmingCharacters(in: .whitespaces)) }
                else if key == "RFC822.SIZE" { meta.size = Int(value.text ?? "") ?? 0 }
                else if key.hasPrefix("BODY[") { meta.body = value.data }
            }
            if meta.uid != 0 { result.append(meta) }
        }
        return result
    }

    // MARK: Operazioni

    public func listMailboxes() async throws -> [IMAPMailbox] {
        try await perform {
            let listed = try await command("LIST \"\" \"*\"")
            var boxes: [IMAPMailbox] = []
            for r in listed where r.values.count >= 5 && r.values[1].text?.uppercased() == "LIST" {
                let flags = (r.values[2].list ?? []).compactMap { $0.text }
                let lowered = flags.map { $0.lowercased() }
                guard let path = r.values[4].text, !lowered.contains("\\noselect"), !lowered.contains("\\nonexistent") else { continue }
                var delimiter = r.values[3].text ?? "/"
                if delimiter.uppercased() == "NIL" { delimiter = "/" }
                boxes.append(IMAPMailbox(path: path, delimiter: delimiter, flags: flags, messages: 0, unseen: 0))
            }
            for i in boxes.indices {
                guard let status = try? await command("STATUS \(Self.quote(boxes[i].path)) (MESSAGES UNSEEN)") else { continue }
                for r in status where r.values.count >= 4 && r.values[1].text?.uppercased() == "STATUS" {
                    let items = r.values[3].list ?? []
                    var k = 0
                    while k + 1 < items.count {
                        let n = Int(items[k + 1].text ?? "") ?? 0
                        if items[k].text?.uppercased() == "MESSAGES" { boxes[i].messages = n }
                        if items[k].text?.uppercased() == "UNSEEN" { boxes[i].unseen = n }
                        k += 2
                    }
                }
            }
            return boxes
        }
    }

    public func search(mailbox: String, criteria: String) async throws -> (uidValidity: UInt32, uids: [UInt32]) {
        try await perform {
            let info = try await select(mailbox)
            let responses = try await command("UID SEARCH \(criteria)")
            var uids: [UInt32] = []
            for r in responses where r.values.count >= 2 && r.values[1].text?.uppercased() == "SEARCH" {
                uids += r.values.dropFirst(2).compactMap { UInt32($0.text ?? "") }
            }
            return (info.uidValidity, uids.sorted())
        }
    }

    public func fetch(mailbox: String, uids: [UInt32], items: String) async throws -> [IMAPMessageMeta] {
        guard !uids.isEmpty else { return [] }
        return try await perform {
            _ = try await select(mailbox)
            var result: [IMAPMessageMeta] = []
            for chunk in uids.chunked(250) {
                result += Self.parseFetch(try await command("UID FETCH \(Self.uidSet(chunk)) (\(items))"))
            }
            return result
        }
    }

    public func store(mailbox: String, uids: [UInt32], flags: [String], add: Bool) async throws {
        guard !uids.isEmpty, !flags.isEmpty else { return }
        try await perform {
            _ = try await select(mailbox)
            try await command("UID STORE \(Self.uidSet(uids)) \(add ? "+" : "-")FLAGS.SILENT (\(flags.joined(separator: " ")))")
        }
    }

    private func expunge(_ set: String) async throws {
        try await command(capabilities.contains("UIDPLUS") ? "UID EXPUNGE \(set)" : "EXPUNGE")
    }

    public func move(mailbox: String, uids: [UInt32], to destination: String) async throws {
        guard !uids.isEmpty else { return }
        try await perform {
            _ = try await select(mailbox)
            let set = Self.uidSet(uids)
            if capabilities.contains("MOVE") {
                try await command("UID MOVE \(set) \(Self.quote(destination))")
            } else {
                try await command("UID COPY \(set) \(Self.quote(destination))")
                try await command("UID STORE \(set) +FLAGS.SILENT (\\Deleted)")
                try await expunge(set)
            }
        }
    }

    public func deletePermanently(mailbox: String, uids: [UInt32]) async throws {
        guard !uids.isEmpty else { return }
        try await perform {
            _ = try await select(mailbox)
            let set = Self.uidSet(uids)
            try await command("UID STORE \(set) +FLAGS.SILENT (\\Deleted)")
            try await expunge(set)
        }
    }

    public func append(mailbox: String, raw: Data, flags: [String], date: Date?) async throws {
        try await perform {
            var cmd = "APPEND \(Self.quote(mailbox))"
            if !flags.isEmpty { cmd += " (\(flags.joined(separator: " ")))" }
            if let date {
                let f = DateFormatter()
                f.locale = Locale(identifier: "en_US_POSIX")
                f.dateFormat = "dd-MMM-yyyy HH:mm:ss Z"
                cmd += " \"\(f.string(from: date))\""
            }
            cmd += " {\(raw.count)}"
            try await command(cmd, literal: raw)
        }
    }

    public func create(mailbox: String) async throws {
        try await perform { try await command("CREATE \(Self.quote(mailbox))") }
    }
}
