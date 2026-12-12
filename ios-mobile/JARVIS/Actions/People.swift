import Contacts

enum ContactMatch {
    case found(name: String, phone: String)
    /// What to tell the owner: not found, several people, no number, or no permission.
    case missing(String)
}

/// Finds who "Ahmed" or "Mom" is in the iPhone's contacts, and their mobile number.
@MainActor
final class People {
    func find(_ name: String) async -> ContactMatch {
        if CNContactStore.authorizationStatus(for: .contacts) == .notDetermined {
            _ = try? await CNContactStore().requestAccess(for: .contacts)
        }
        let status = CNContactStore.authorizationStatus(for: .contacts)
        guard status == .authorized || status == .limited else {
            return .missing("I can't see your contacts. Allow Contacts for JARVIS in Settings > Apps > JARVIS.")
        }
        return await Task.detached { People.search(name) }.value
    }

    nonisolated static func search(_ name: String) -> ContactMatch {
        let store = CNContactStore()
        let keys = [CNContactGivenNameKey, CNContactFamilyNameKey, CNContactNicknameKey, CNContactPhoneNumbersKey] as [CNKeyDescriptor]
        let wanted = name.lowercased()
        var people = (try? store.unifiedContacts(matching: CNContact.predicateForContacts(matchingName: name), keysToFetch: keys)) ?? []
        if people.isEmpty {
            let request = CNContactFetchRequest(keysToFetch: keys)
            try? store.enumerateContacts(with: request) { contact, _ in
                if contact.nickname.lowercased() == wanted { people.append(contact) }
            }
        }
        guard !people.isEmpty else { return .missing("I couldn't find \(name) in your contacts.") }
        let withPhones = people.filter { !$0.phoneNumbers.isEmpty }
        guard !withPhones.isEmpty else { return .missing("\(display(people[0])) has no phone number saved.") }
        var pick = withPhones
        if pick.count > 1 {
            let exact = pick.filter { display($0).lowercased() == wanted || $0.nickname.lowercased() == wanted }
            if exact.count == 1 { pick = exact }
        }
        guard pick.count == 1, let person = pick.first else {
            let names = pick.prefix(3).map(display)
            return .missing("I found \(names.joined(separator: ", ")). Say the full name.")
        }
        let mobile = person.phoneNumbers.first {
            $0.label == CNLabelPhoneNumberMobile || $0.label == CNLabelPhoneNumberiPhone
        } ?? person.phoneNumbers[0]
        return .found(name: display(person), phone: mobile.value.stringValue)
    }

    nonisolated static func display(_ contact: CNContact) -> String {
        let full = [contact.givenName, contact.familyName].filter { !$0.isEmpty }.joined(separator: " ")
        return full.isEmpty ? contact.nickname : full
    }
}
