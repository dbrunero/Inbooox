import Foundation
import CryptoKit

/// Conversioni tra testo semplice e HTML per firme e messaggi, e gestione delle immagini incorporate.
public enum HTMLMail {
    /// Prefisso dei segnaposto che negli editor sostituiscono le immagini (i `data:` sarebbero lunghissimi da mostrare).
    public static let tokenPrefix = "inbooox-img:"
    /// Dimensione massima di un'immagine da incorporare in una firma o in un messaggio.
    public static let maxImageBytes = 1_500_000

    /// Testo semplice → HTML, carattere per carattere: escape(a + b) == escape(a) + escape(b).
    public static func escape(_ text: String) -> String {
        var out = ""
        out.reserveCapacity(text.count + 16)
        for ch in text {
            switch ch {
            case "&": out += "&amp;"
            case "<": out += "&lt;"
            case ">": out += "&gt;"
            case "\"": out += "&quot;"
            case "\r\n", "\n": out += "<br>\n"
            case "\r": break
            default: out.append(ch)
            }
        }
        return out
    }

    private static func regex(_ pattern: String) -> NSRegularExpression {
        // swiftlint:disable:next force_try
        try! NSRegularExpression(pattern: pattern, options: [.caseInsensitive, .dotMatchesLineSeparators])
    }

    private static let dropBlocks = regex("<(head|style|script|title)\\b[^>]*>.*?</\\1\\s*>")
    private static let lineBreak = regex("<br\\s*/?>[ \\t]*(\\r?\\n)?")
    private static let image = regex("<img\\b[^>]*>")
    private static let altAttr = regex("\\balt\\s*=\\s*(\"([^\"]*)\"|'([^']*)')")
    private static let blockEnd = regex("</(p|div|h[1-6]|li|tr|table|blockquote|ul|ol)\\s*>")
    private static let listItem = regex("<li\\b[^>]*>")
    private static let anyTag = regex("<!--.*?-->|<[^>]+>")
    private static let rawNewline = regex("[ \\t]*\\r?\\n[ \\t]*")
    private static let entity = regex("&(#x[0-9a-f]+|#[0-9]+|[a-z]+);")
    private static let manyBreaks = regex("\n{3,}")

    private static func replace(_ re: NSRegularExpression, in s: String, with template: String) -> String {
        re.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: template)
    }

    /// HTML → testo semplice. Inverte `escape`: toPlain(escape(x)) == x.
    public static func toPlain(_ html: String) -> String {
        let nl = "\u{1}"
        var s = replace(dropBlocks, in: html, with: "")
        s = replace(lineBreak, in: s, with: nl)
        // Le immagini diventano il loro testo alternativo.
        let ns = s as NSString
        var out = ""
        var last = 0
        for m in image.matches(in: s, range: NSRange(location: 0, length: ns.length)) {
            out += ns.substring(with: NSRange(location: last, length: m.range.location - last))
            let tag = ns.substring(with: m.range)
            let tns = tag as NSString
            var alt = "[immagine]"
            if let a = altAttr.firstMatch(in: tag, range: NSRange(location: 0, length: tns.length)) {
                let r = a.range(at: 2).location != NSNotFound ? a.range(at: 2) : a.range(at: 3)
                let value = tns.substring(with: r).trimmingCharacters(in: .whitespaces)
                if !value.isEmpty { alt = value }
            }
            out += alt.replacingOccurrences(of: "<", with: "&lt;")
            last = m.range.location + m.range.length
        }
        out += ns.substring(from: last)
        s = replace(blockEnd, in: out, with: nl)
        s = replace(listItem, in: s, with: "• ")
        s = replace(anyTag, in: s, with: "")
        s = replace(rawNewline, in: s, with: " ")
        s = decodeEntities(s).replacingOccurrences(of: nl, with: "\n")
        return replace(manyBreaks, in: s, with: "\n\n")
    }

    public static func decodeEntities(_ s: String) -> String {
        let named = ["amp": "&", "lt": "<", "gt": ">", "quot": "\"", "apos": "'", "nbsp": "\u{00A0}", "euro": "€", "copy": "©", "reg": "®",
                     "egrave": "è", "eacute": "é", "agrave": "à", "igrave": "ì", "ograve": "ò", "ugrave": "ù", "hellip": "…", "mdash": "—", "ndash": "–"]
        let ns = s as NSString
        var out = ""
        var last = 0
        for m in entity.matches(in: s, range: NSRange(location: 0, length: ns.length)) {
            out += ns.substring(with: NSRange(location: last, length: m.range.location - last))
            let name = ns.substring(with: m.range(at: 1))
            var replacement: String?
            if name.hasPrefix("#x") || name.hasPrefix("#X") {
                replacement = UInt32(name.dropFirst(2), radix: 16).flatMap(Unicode.Scalar.init).map { String(Character($0)) }
            } else if name.hasPrefix("#") {
                replacement = UInt32(name.dropFirst()).flatMap(Unicode.Scalar.init).map { String(Character($0)) }
            } else {
                replacement = named[name.lowercased()]
            }
            out += (replacement ?? ns.substring(with: m.range)).replacingOccurrences(of: "\u{00A0}", with: " ")
            last = m.range.location + m.range.length
        }
        return out + ns.substring(from: last)
    }

    // MARK: Immagini

    private static let dataURI = regex("data:(image/[a-z0-9.+-]+);base64,([a-z0-9+/=\\s]+)")

    public static func dataURI(data: Data, mimeType: String) -> String { "data:\(mimeType);base64,\(data.base64EncodedString())" }

    /// Il segnaposto di un'immagine: dipende solo dal contenuto, così la stessa immagine ha sempre lo stesso.
    public static func token(for dataURI: String) -> String {
        let digest = SHA256.hash(data: Data(dataURI.utf8))
        return tokenPrefix + digest.prefix(8).map { String(format: "%02x", $0) }.joined()
    }

    /// Sostituisce le immagini `data:` con segnaposto brevi, da mostrare negli editor.
    public static func collapseImages(_ html: String) -> (html: String, images: [String: String]) {
        let ns = html as NSString
        var out = ""
        var images: [String: String] = [:]
        var last = 0
        for m in dataURI.matches(in: html, range: NSRange(location: 0, length: ns.length)) {
            out += ns.substring(with: NSRange(location: last, length: m.range.location - last))
            let uri = ns.substring(with: m.range).filter { !$0.isWhitespace }
            let t = token(for: uri)
            images[t] = uri
            out += t
            last = m.range.location + m.range.length
        }
        return (out + ns.substring(from: last), images)
    }

    /// Rimette le immagini al posto dei segnaposto.
    public static func expandImages(_ html: String, _ images: [String: String]) -> String {
        guard !images.isEmpty, html.contains(tokenPrefix) else { return html }
        var out = html
        for (t, uri) in images { out = out.replacingOccurrences(of: t, with: uri) }
        return out
    }

    /// Il tag di un'immagine da incorporare.
    public static func imageTag(source: String, alt: String = "") -> String {
        "<img src=\"\(source)\" alt=\"\(escape(alt))\" style=\"max-width:100%;height:auto\">"
    }

    public struct InlineImage: Sendable, Hashable {
        public var contentID: String
        public var mimeType: String
        public var data: Data
    }

    /// Le immagini `data:` diventano parti `cid:` (molti programmi di posta, Gmail compreso, non mostrano i `data:`).
    public static func extractInline(_ html: String, domain: String) -> (html: String, images: [InlineImage]) {
        let ns = html as NSString
        var out = ""
        var images: [InlineImage] = []
        var byURI: [String: String] = [:]
        var last = 0
        for m in dataURI.matches(in: html, range: NSRange(location: 0, length: ns.length)) {
            out += ns.substring(with: NSRange(location: last, length: m.range.location - last))
            let uri = ns.substring(with: m.range).filter { !$0.isWhitespace }
            if let cid = byURI[uri] {
                out += "cid:" + cid
            } else if let data = Data(base64Encoded: ns.substring(with: m.range(at: 2)).filter { !$0.isWhitespace }) {
                let cid = "img\(images.count + 1).\(UUID().uuidString.lowercased().prefix(12))@\(domain)"
                images.append(InlineImage(contentID: cid, mimeType: ns.substring(with: m.range(at: 1)).lowercased(), data: data))
                byURI[uri] = cid
                out += "cid:" + cid
            } else {
                out += ns.substring(with: m.range)
            }
            last = m.range.location + m.range.length
        }
        return (out + ns.substring(from: last), images)
    }

    /// Un frammento HTML diventa un documento completo, con uno stile di base leggibile ovunque.
    public static func document(_ fragment: String) -> String {
        if fragment.range(of: "<html", options: .caseInsensitive) != nil { return fragment }
        return "<!doctype html>\n<html><head><meta charset=\"utf-8\"></head>\n"
            + "<body style=\"font-family:-apple-system,'Segoe UI',Helvetica,Arial,sans-serif;font-size:14px;line-height:1.45\">\n"
            + fragment + "\n</body></html>"
    }

    /// Il corpo HTML di un messaggio scritto in testo semplice ma con una firma HTML (`nil` se la firma non c'è più).
    public static func render(plainBody body: String, signatureBlock: String, quote: String, signatureHTML: String) -> String? {
        guard !signatureBlock.isEmpty, !signatureHTML.isEmpty,
              let r = SignatureInsertion.locate(block: signatureBlock, in: body, quote: quote) else { return nil }
        return escape(String(body[..<r.lowerBound])) + SignatureInsertion.htmlBlock(signatureHTML) + escape(String(body[r.upperBound...]))
    }
}
