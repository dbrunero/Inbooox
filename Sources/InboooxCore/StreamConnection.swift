import Foundation

public struct StreamError: Error, LocalizedError, Sendable {
    public let message: String
    public var errorDescription: String? { message }
}

/// Connessione TCP a righe, con TLS implicito o STARTTLS. Usata da IMAP e SMTP.
final class StreamConnection: @unchecked Sendable {
    private let session: URLSession
    private let task: URLSessionStreamTask
    private var buffer = Data()
    private static let crlf = Data([13, 10])

    init(host: String, port: Int, security: ConnectionSecurity) {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 90
        session = URLSession(configuration: config)
        task = session.streamTask(withHostName: host, port: port)
        task.resume()
        if security == .tls { task.startSecureConnection() }
    }

    func startTLS() { task.startSecureConnection() }

    private func fill() async throws {
        do {
            let (data, atEOF) = try await task.readData(ofMinLength: 1, maxLength: 1 << 16, timeout: 90)
            if let data, !data.isEmpty { buffer.append(data) }
            else if atEOF { throw StreamError(message: "Connessione chiusa dal server") }
        } catch let e as StreamError {
            throw e
        } catch {
            throw StreamError(message: error.localizedDescription)
        }
    }

    /// Una riga senza il CRLF finale.
    func readLine() async throws -> Data {
        var scanned = 0
        while true {
            let from = max(0, scanned - 1)
            if from < buffer.count, let r = buffer.range(of: Self.crlf, in: from..<buffer.count) {
                let line = buffer.subdata(in: 0..<r.lowerBound)
                buffer = buffer.subdata(in: r.upperBound..<buffer.count)
                return line
            }
            scanned = buffer.count
            try await fill()
        }
    }

    func read(count: Int) async throws -> Data {
        while buffer.count < count { try await fill() }
        let out = buffer.subdata(in: 0..<count)
        buffer = buffer.subdata(in: count..<buffer.count)
        return out
    }

    func write(_ data: Data) async throws {
        do { try await task.write(data, timeout: 90) }
        catch { throw StreamError(message: error.localizedDescription) }
    }

    func close() {
        task.cancel()
        session.invalidateAndCancel()
    }
}
