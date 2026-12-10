import Foundation
import SQLite3

private let SQLITE_TRANSIENT = unsafeBitCast(-1, to: sqlite3_destructor_type.self)

public enum SQLValue: Sendable {
    case int(Int64), double(Double), text(String), blob(Data), null

    public init(_ v: String?) { self = v.map { .text($0) } ?? .null }
    public init(_ v: Int) { self = .int(Int64(v)) }
    public init(_ v: Bool) { self = .int(v ? 1 : 0) }
    public init(_ v: Date) { self = .double(v.timeIntervalSince1970) }

    public var string: String {
        switch self {
        case .text(let s): return s
        case .int(let i): return String(i)
        case .double(let d): return String(d)
        default: return ""
        }
    }
    public var int: Int {
        switch self {
        case .int(let i): return Int(i)
        case .double(let d): return Int(d)
        case .text(let s): return Int(s) ?? 0
        default: return 0
        }
    }
    public var double: Double {
        switch self {
        case .double(let d): return d
        case .int(let i): return Double(i)
        default: return 0
        }
    }
    public var bool: Bool { int != 0 }
    public var date: Date { Date(timeIntervalSince1970: double) }
}

public struct SQLRow {
    let index: [String: Int]
    let values: [SQLValue]
    public subscript(_ name: String) -> SQLValue { index[name].map { values[$0] } ?? .null }
}

/// Involucro minimo attorno a SQLite (la libreria di sistema, nessuna dipendenza).
public final class SQLiteDB: @unchecked Sendable {
    private var db: OpaquePointer?
    private let lock = NSRecursiveLock()

    public init(path: String) throws {
        if sqlite3_open_v2(path, &db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_FULLMUTEX, nil) != SQLITE_OK {
            throw MailError("Impossibile aprire il database in \(path)")
        }
        try execute("PRAGMA journal_mode=WAL")
    }

    deinit { sqlite3_close(db) }

    private var lastError: String { String(cString: sqlite3_errmsg(db)) }

    private func prepare(_ sql: String, _ params: [SQLValue]) throws -> OpaquePointer {
        var stmt: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &stmt, nil) == SQLITE_OK, let stmt else { throw MailError("SQL: \(lastError)") }
        for (i, p) in params.enumerated() {
            let n = Int32(i + 1)
            switch p {
            case .int(let v): sqlite3_bind_int64(stmt, n, v)
            case .double(let v): sqlite3_bind_double(stmt, n, v)
            case .text(let v): sqlite3_bind_text(stmt, n, v, -1, SQLITE_TRANSIENT)
            case .blob(let v): _ = v.withUnsafeBytes { sqlite3_bind_blob(stmt, n, $0.baseAddress, Int32(v.count), SQLITE_TRANSIENT) }
            case .null: sqlite3_bind_null(stmt, n)
            }
        }
        return stmt
    }

    public func execute(_ sql: String, _ params: [SQLValue] = []) throws {
        lock.lock(); defer { lock.unlock() }
        let stmt = try prepare(sql, params)
        defer { sqlite3_finalize(stmt) }
        var rc = sqlite3_step(stmt)
        while rc == SQLITE_ROW { rc = sqlite3_step(stmt) }
        guard rc == SQLITE_DONE else { throw MailError("SQL: \(lastError)") }
    }

    public func query(_ sql: String, _ params: [SQLValue] = []) throws -> [SQLRow] {
        lock.lock(); defer { lock.unlock() }
        let stmt = try prepare(sql, params)
        defer { sqlite3_finalize(stmt) }
        let count = Int(sqlite3_column_count(stmt))
        var index: [String: Int] = [:]
        for i in 0..<count { index[String(cString: sqlite3_column_name(stmt, Int32(i)))] = i }
        var rows: [SQLRow] = []
        while sqlite3_step(stmt) == SQLITE_ROW {
            var values: [SQLValue] = []
            values.reserveCapacity(count)
            for i in 0..<Int32(count) {
                switch sqlite3_column_type(stmt, i) {
                case SQLITE_INTEGER: values.append(.int(sqlite3_column_int64(stmt, i)))
                case SQLITE_FLOAT: values.append(.double(sqlite3_column_double(stmt, i)))
                case SQLITE_TEXT: values.append(.text(String(cString: sqlite3_column_text(stmt, i))))
                case SQLITE_BLOB:
                    let n = Int(sqlite3_column_bytes(stmt, i))
                    values.append(.blob(sqlite3_column_blob(stmt, i).map { Data(bytes: $0, count: n) } ?? Data()))
                default: values.append(.null)
                }
            }
            rows.append(SQLRow(index: index, values: values))
        }
        return rows
    }

    public func transaction(_ body: () throws -> Void) throws {
        lock.lock(); defer { lock.unlock() }
        try execute("BEGIN")
        do { try body(); try execute("COMMIT") }
        catch { try? execute("ROLLBACK"); throw error }
    }
}
