import Foundation
import Security

/// Password e token stanno solo nel Portachiavi di macOS, mai nel database.
public enum Keychain {
    public static let service = "app.inbooox"

    private static func base(_ key: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: key]
    }

    @discardableResult
    public static func set(_ value: String, for key: String) -> Bool {
        SecItemDelete(base(key) as CFDictionary)
        guard !value.isEmpty else { return true }
        var item = base(key)
        item[kSecValueData as String] = Data(value.utf8)
        return SecItemAdd(item as CFDictionary, nil) == errSecSuccess
    }

    public static func get(_ key: String) -> String? {
        var query = base(key)
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        guard SecItemCopyMatching(query as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    public static func remove(_ key: String) { SecItemDelete(base(key) as CFDictionary) }

    public static func passwordKey(_ accountID: String) -> String { "password-" + accountID }
    public static func gmailRefreshKey(_ accountID: String) -> String { "gmail-refresh-" + accountID }
    public static func gmailSecretKey(_ accountID: String) -> String { "gmail-secret-" + accountID }
}
