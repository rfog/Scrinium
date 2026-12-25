import AppKit
import Foundation

// A process of its own, and a source of its own: if it does not compile, the pages are still read.
// A line of JSON in, a line of JSON out, until the input is closed.

struct Request: Decodable {
    let language: String
    let words: [String]?
    let suggest: String?
}
struct Answer: Encodable {
    var known: Bool
    var words: [String]
}

let checker = NSSpellChecker.shared

/// «es» is «es», or «es_ES» where the dictionaries have a country.
func dictionary(for language: String) -> String? {
    let all = checker.availableLanguages
    return all.first { $0 == language } ?? all.first { $0.hasPrefix(language + "_") || $0.hasPrefix(language + "-") }
}

func answer(_ request: Request) -> Answer {
    guard let language = dictionary(for: request.language) else { return Answer(known: false, words: []) }
    if let word = request.suggest {
        let all = NSRange(location: 0, length: (word as NSString).length)
        return Answer(known: true, words: checker.guesses(forWordRange: all, in: word, language: language, inSpellDocumentWithTag: 0) ?? [])
    }
    let unknown = (request.words ?? []).filter { word in
        checker.checkSpelling(of: word, startingAt: 0, language: language, wrap: false, inSpellDocumentWithTag: 0, wordCount: nil).location != NSNotFound
    }
    return Answer(known: true, words: unknown)
}

while let line = readLine() {
    autoreleasepool {
        var result = Answer(known: false, words: [])
        if let data = line.data(using: .utf8), let request = try? JSONDecoder().decode(Request.self, from: data) { result = answer(request) }
        let encoded = (try? JSONEncoder().encode(result)) ?? Data("{\"known\":false,\"words\":[]}".utf8)
        FileHandle.standardOutput.write(encoded + Data("\n".utf8))
    }
}
