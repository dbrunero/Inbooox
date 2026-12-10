import Foundation

public enum SMTPClient {
    private static func reply(_ s: StreamConnection) async throws -> (code: Int, lines: [String]) {
        var lines: [String] = []
        while true {
            let line = String(decoding: try await s.readLine(), as: UTF8.self)
            lines.append(line)
            let chars = Array(line)
            if chars.count < 4 || chars[3] != "-" { break }
        }
        return (Int(lines.last?.prefix(3) ?? "") ?? 0, lines)
    }

    @discardableResult
    private static func send(_ s: StreamConnection, _ line: String?, expect: [Int], hide: Bool = false) async throws -> [String] {
        if let line { try await s.write(Data((line + "\r\n").utf8)) }
        let r = try await reply(s)
        guard expect.contains(r.code) else {
            let shown = hide ? "autenticazione" : (line?.components(separatedBy: " ").first ?? "connessione")
            throw MailError("Il server SMTP ha rifiutato \(shown): \(r.lines.last ?? "nessuna risposta")")
        }
        return r.lines
    }

    /// Normalizza i fine riga a CRLF e raddoppia i punti a inizio riga.
    static func dotStuff(_ raw: Data) -> Data {
        var out = Data()
        out.reserveCapacity(raw.count + 1024)
        for var line in raw.split(separator: 10, omittingEmptySubsequences: false) {
            if line.last == 13 { line = line.dropLast() }
            if line.first == 46 { out.append(46) }
            out.append(contentsOf: line)
            out.append(contentsOf: [13, 10])
        }
        return out
    }

    /// - Returns: `false` se era richiesta la ricevuta di consegna ma il server non la supporta (il messaggio parte comunque).
    @discardableResult
    public static func send(host: String, port: Int, security: ConnectionSecurity, username: String, password: String,
                            from: String, recipients: [String], raw: Data, deliveryReceipt: Bool = false) async throws -> Bool {
        guard !recipients.isEmpty else { throw MailError("Nessun destinatario.") }
        let s = StreamConnection(host: host, port: port, security: security)
        defer { s.close() }
        try await send(s, nil, expect: [220])
        var caps = try await send(s, "EHLO localhost", expect: [250])
        if security == .starttls {
            try await send(s, "STARTTLS", expect: [220])
            s.startTLS()
            caps = try await send(s, "EHLO localhost", expect: [250])
        }
        if !username.isEmpty {
            let auth = caps.first { $0.uppercased().dropFirst(4).hasPrefix("AUTH") }?.uppercased() ?? "AUTH PLAIN"
            if auth.contains("PLAIN") {
                let token = Data("\u{0}\(username)\u{0}\(password)".utf8).base64EncodedString()
                try await send(s, "AUTH PLAIN \(token)", expect: [235], hide: true)
            } else {
                try await send(s, "AUTH LOGIN", expect: [334], hide: true)
                try await send(s, Data(username.utf8).base64EncodedString(), expect: [334], hide: true)
                try await send(s, Data(password.utf8).base64EncodedString(), expect: [235], hide: true)
            }
        }
        // Ricevuta di consegna: estensione DSN (RFC 3461), solo se il server la dichiara.
        let dsn = deliveryReceipt && caps.contains { $0.uppercased().dropFirst(4).trimmingCharacters(in: .whitespaces) == "DSN" }
        try await send(s, "MAIL FROM:<\(from)>" + (dsn ? " RET=HDRS" : ""), expect: [250])
        for r in recipients { try await send(s, "RCPT TO:<\(r)>" + (dsn ? " NOTIFY=SUCCESS,FAILURE,DELAY" : ""), expect: [250, 251]) }
        try await send(s, "DATA", expect: [354])
        try await s.write(dotStuff(raw) + Data(".\r\n".utf8))
        try await send(s, nil, expect: [250])
        _ = try? await send(s, "QUIT", expect: [221])
        return dsn || !deliveryReceipt
    }
}
