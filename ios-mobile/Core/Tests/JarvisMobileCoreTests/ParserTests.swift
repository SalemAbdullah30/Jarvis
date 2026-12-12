import XCTest
@testable import JarvisMobileCore

final class ParserTests: XCTestCase {
    private func parse(_ text: String) -> Command? { CommandParser.parse(text) }

    func testApps() {
        XCTAssertEqual(parse("Open WhatsApp"), .openApp("WhatsApp"))
        XCTAssertEqual(parse("Hey Jarvis, switch to Spotify please"), .openApp("Spotify"))
        XCTAssertEqual(parse("go back to YouTube"), .openApp("YouTube"))
        XCTAssertEqual(parse("open the calendar app"), .openApp("calendar"))
        XCTAssertEqual(parse("close Instagram"), .closeApp("Instagram"))
        XCTAssertEqual(parse("go home"), .goHome)
        XCTAssertEqual(parse("show me the app switcher"), .appSwitcher)
        XCTAssertNil(parse("open WhatsApp and message Ahmed"))
    }

    func testAppCatalog() {
        XCTAssertEqual(AppCatalog.find("whats app")?.name, "WhatsApp")
        XCTAssertEqual(AppCatalog.find("the YouTube app")?.name, "YouTube")
        XCTAssertEqual(AppCatalog.find("insta")?.name, "Instagram")
        XCTAssertEqual(AppCatalog.find("google maps")?.name, "Google Maps")
        XCTAssertNil(AppCatalog.find("zz"))
        let mine = AppCatalog.parseCustom("Canvas = canvas-student://\nbroken line")
        XCTAssertEqual(mine, [AppLink(name: "Canvas", urls: ["canvas-student://"])])
        XCTAssertEqual(AppCatalog.find("canvas", extra: mine)?.urls, ["canvas-student://"])
    }

    func testMessages() {
        XCTAssertEqual(parse("Message Ahmed on WhatsApp saying I'm on my way"),
                       .message(to: "Ahmed", text: "I'm on my way", via: .whatsapp))
        XCTAssertEqual(parse("send a WhatsApp to Sara: see you at 5"),
                       .message(to: "Sara", text: "see you at 5", via: .whatsapp))
        XCTAssertEqual(parse("send a message to my mom on WhatsApp that I'll be late"),
                       .message(to: "mom", text: "I'll be late", via: .whatsapp))
        XCTAssertEqual(parse("text Mom saying call me"), .message(to: "Mom", text: "call me", via: .messages))
        XCTAssertEqual(parse("type in WhatsApp: hello there"), .message(to: nil, text: "hello there", via: .whatsapp))
        XCTAssertEqual(parse("type see you at 5"), .type("see you at 5"))
        XCTAssertEqual(CommandParser.parseLoose("write good morning everyone"), .type("good morning everyone"))
        XCTAssertNil(parse("tell me saying hi"))
    }

    func testAlarms() {
        XCTAssertEqual(parse("set an alarm for 7 am"),
                       .setAlarm(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am), label: nil))
        XCTAssertEqual(parse("wake me up at 6:30 tomorrow"),
                       .setAlarm(.clock(.offset(1), hour: 6, minute: 30, meridiem: .unknown), label: nil))
        XCTAssertEqual(parse("set an alarm for 7 called gym"),
                       .setAlarm(.clock(.unspecified, hour: 7, minute: 0, meridiem: .unknown), label: "Gym"))
        XCTAssertEqual(parse("set an alarm"), .setAlarm(nil, label: nil))
        XCTAssertEqual(parse("delete all alarms"), .deleteAllAlarms)
        XCTAssertEqual(parse("delete the 7 am alarm"), .deleteAlarm(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am)))
        XCTAssertEqual(parse("turn off my 7 am alarm"), .deleteAlarm(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am)))
        XCTAssertEqual(parse("cancel my alarm for tomorrow"), .deleteAlarm(.day(.offset(1))))
        XCTAssertEqual(parse("stop the alarm"), .stopAlarm)
        XCTAssertEqual(parse("close alarm"), .stopAlarm)
        XCTAssertEqual(parse("what alarms do I have"), .listAlarms)
        XCTAssertEqual(parse("set a timer for 10 minutes"), .timer(seconds: 600))
        XCTAssertEqual(parse("10 minute timer"), .timer(seconds: 600))
        XCTAssertEqual(parse("start a timer for an hour and a half"), .timer(seconds: 5400))
        XCTAssertEqual(parse("cancel the timer"), .cancelTimer)
        XCTAssertEqual(parse("stop the timer"), .stopAlarm)
    }

    func testCalendarAndReminders() {
        XCTAssertEqual(parse("add a meeting with Omar tomorrow at 3 pm"),
                       .addEvent(title: "Meeting with Omar", when: .clock(.offset(1), hour: 3, minute: 0, meridiem: .pm), minutes: nil))
        XCTAssertEqual(parse("add dentist to my calendar on Friday at 10 for 2 hours"),
                       .addEvent(title: "Dentist", when: .clock(.weekday(6), hour: 10, minute: 0, meridiem: .unknown), minutes: 120))
        XCTAssertEqual(parse("what's on my calendar tomorrow"), .listEvents(.offset(1)))
        XCTAssertEqual(parse("what's on today"), .listEvents(.offset(0)))
        XCTAssertEqual(parse("cancel my dentist appointment on Friday"), .deleteEvent(words: "dentist", day: .weekday(6)))
        XCTAssertEqual(parse("create a calendar called Gym"), .newCalendar("Gym"))
        XCTAssertEqual(parse("remind me to call mom at 5 pm"),
                       .reminder("Call mom", .clock(.unspecified, hour: 5, minute: 0, meridiem: .pm)))
        XCTAssertEqual(parse("remind me in 10 minutes to check the oven"), .reminder("Check the oven", .after(seconds: 600)))
        XCTAssertEqual(parse("remind me to buy milk"), .reminder("Buy milk", nil))
    }

    func testPhoneBits() {
        XCTAssertEqual(parse("turn on the flashlight"), .torch(true))
        XCTAssertEqual(parse("flashlight off"), .torch(false))
        XCTAssertEqual(parse("brightness to 40%"), .brightness(40))
        XCTAssertEqual(parse("make the screen brighter"), .brighter(true))
        XCTAssertEqual(parse("call Mom"), .call("Mom"))
        XCTAssertEqual(parse("run shortcut Good Night"), .runShortcut("Good Night"))
        XCTAssertEqual(parse("run my bedtime shortcut"), .runShortcut("bedtime"))
        XCTAssertEqual(parse("search for pizza near me"), .search("pizza near me"))
        XCTAssertEqual(parse("never mind"), .nevermind)
        XCTAssertEqual(parse("what can you do"), .help)
        XCTAssertNil(parse("write a polite message to Ahmed saying I'll be late"))
    }

    func testPhoneNumbers() {
        XCTAssertEqual(PhoneNumbers.international("(541) 555-1234", defaultCountryCode: "1"), "15415551234")
        XCTAssertEqual(PhoneNumbers.international("+965 9999 1234", defaultCountryCode: "1"), "96599991234")
        XCTAssertEqual(PhoneNumbers.international("00965 99991234", defaultCountryCode: "1"), "96599991234")
        XCTAssertEqual(PhoneNumbers.international("9999 1234", defaultCountryCode: "965"), "96599991234")
        XCTAssertEqual(PhoneNumbers.international("07700 900123", defaultCountryCode: "44"), "447700900123")
        XCTAssertNil(PhoneNumbers.international("123", defaultCountryCode: "1"))
        XCTAssertEqual(PhoneNumbers.countryCode(region: "KW"), "965")
    }
}

final class TimeTests: XCTestCase {
    private var calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        return calendar
    }()

    /// Friday 11 December 2026, at the given hour (UTC).
    private func friday(_ hour: Int, _ minute: Int = 0) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 12, day: 11, hour: hour, minute: minute))!
    }

    private func date(_ day: Int, _ hour: Int, _ minute: Int = 0) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 12, day: day, hour: hour, minute: minute))!
    }

    func testFinding() {
        XCTAssertEqual(TimeParser.find("in 10 minutes")?.when, .after(seconds: 600))
        XCTAssertEqual(TimeParser.find("in half an hour")?.when, .after(seconds: 1800))
        XCTAssertEqual(TimeParser.find("Friday at 5 pm")?.when, .clock(.weekday(6), hour: 5, minute: 0, meridiem: .pm))
        XCTAssertEqual(TimeParser.find("tomorrow morning at 6")?.when, .clock(.offset(1), hour: 6, minute: 0, meridiem: .am))
        XCTAssertEqual(TimeParser.find("at 7:30 a.m.")?.when, .clock(.unspecified, hour: 7, minute: 30, meridiem: .am))
        XCTAssertEqual(TimeParser.find("at noon")?.when, .clock(.unspecified, hour: 12, minute: 0, meridiem: .pm))
        XCTAssertEqual(TimeParser.find("tonight at 9")?.when, .clock(.offset(0), hour: 9, minute: 0, meridiem: .pm))
        XCTAssertEqual(TimeParser.find("at seven thirty")?.when, .clock(.unspecified, hour: 7, minute: 30, meridiem: .unknown))
        XCTAssertEqual(TimeParser.find("lunch with Sara on Monday")?.rest, "lunch with Sara")
        XCTAssertEqual(TimeParser.find("lunch with Sara on Monday")?.when, .day(.weekday(2)))
        XCTAssertNil(TimeParser.find("buy 2 tickets"))
        XCTAssertNil(TimeParser.find("at 25:00"))
        XCTAssertEqual(TimeParser.duration("for 2 hours")?.seconds, 7200)
    }

    func testResolving() {
        let now = friday(10)
        func resolve(_ when: When, morning: Bool = true, at time: Date? = nil) -> Date? {
            TimeParser.resolve(when, now: time ?? now, calendar: calendar, preferMorning: morning)
        }
        XCTAssertEqual(resolve(.after(seconds: 600)), friday(10, 10))
        // 7 with no am/pm at 10 am: 7 pm today; at 10 pm: 7 am tomorrow.
        XCTAssertEqual(resolve(.clock(.unspecified, hour: 7, minute: 0, meridiem: .unknown)), friday(19))
        XCTAssertEqual(resolve(.clock(.unspecified, hour: 7, minute: 0, meridiem: .unknown), at: friday(22)), date(12, 7))
        XCTAssertEqual(resolve(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am)), date(12, 7))
        // Tomorrow at 3: an event means 3 pm, an alarm 3 am.
        XCTAssertEqual(resolve(.clock(.offset(1), hour: 3, minute: 0, meridiem: .unknown), morning: false), date(12, 15))
        XCTAssertEqual(resolve(.clock(.offset(1), hour: 3, minute: 0, meridiem: .unknown)), date(12, 3))
        // Friday 9 am has passed this Friday: next Friday.
        XCTAssertEqual(resolve(.clock(.weekday(6), hour: 9, minute: 0, meridiem: .am)), date(18, 9))
        XCTAssertEqual(resolve(.clock(.weekday(2), hour: 9, minute: 0, meridiem: .am)), date(14, 9))
        XCTAssertNil(resolve(.clock(.offset(0), hour: 8, minute: 0, meridiem: .am)))
        XCTAssertEqual(resolve(.day(.offset(1))), date(12, 0))
    }

    func testMatching() {
        let now = friday(10)
        func fits(_ when: When, _ date: Date) -> Bool { TimeParser.matches(when, date, now: now, calendar: calendar) }
        XCTAssertTrue(fits(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am), date(12, 7)))
        XCTAssertTrue(fits(.clock(.unspecified, hour: 7, minute: 0, meridiem: .unknown), friday(19)))
        XCTAssertFalse(fits(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am), friday(19)))
        XCTAssertFalse(fits(.clock(.unspecified, hour: 7, minute: 0, meridiem: .am), date(12, 7, 30)))
        XCTAssertTrue(fits(.day(.offset(1)), date(12, 21)))
        XCTAssertFalse(fits(.clock(.offset(1), hour: 7, minute: 0, meridiem: .am), date(13, 7)))
        XCTAssertTrue(fits(.day(.weekday(2)), date(14, 9)))
    }

    func testSaying() {
        let now = friday(10)
        XCTAssertEqual(Spoken.time(friday(19), now: now, calendar: calendar), "7 PM")
        XCTAssertEqual(Spoken.time(date(12, 7, 30), now: now, calendar: calendar), "tomorrow at 7:30 AM")
        XCTAssertEqual(Spoken.time(date(14, 9), now: now, calendar: calendar), "Monday at 9 AM")
        XCTAssertEqual(Spoken.list(["a", "b", "c"]), "a, b and c")
    }
}
