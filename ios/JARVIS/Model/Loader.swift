import Observation
import SwiftUI

/// What one screen shows, from the server. A refresh that fails keeps what was there and says why.
@MainActor @Observable
final class Loader<Value> {
    var value: Value?
    private(set) var problem: String?
    private(set) var loading = false

    func load(_ ask: () async throws -> Value) async {
        loading = true
        defer { loading = false }
        do {
            value = try await ask()
            problem = nil
        } catch is CancellationError { } catch { problem = error.localizedDescription }
    }
}
