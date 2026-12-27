import XCTest
@testable import JARVIS

final class LinkTests: XCTestCase {
    /// The same input as PhoneAuth.Sign on the server, whose answer this is.
    func testSignatureIsTheServers() {
        XCTAssertEqual(JarvisLink.sign(token: "secret", method: "post", path: "/phone/ask", time: "1766786400", nonce: "abcdef0123456789", body: Data(#"{"text":"مرحبا"}"#.utf8)), "8691663aa1d6f117649698e1e8697603f416d901fe7a25c508dde2bfcd59615d")
    }

    func testAPairingFromVersion010IsStillRead() throws {
        let old = try JSONDecoder().decode(PairInfo.self, from: Data(#"{"host":"jarvis","port":47830,"id":"a1","token":"t","pc":"Home server","owner":"Salem"}"#.utf8))
        XCTAssertEqual(old.host, "jarvis")
        XCTAssertTrue(PairStore.save(old))
        XCTAssertEqual(PairStore.load(), old)
        PairStore.clear()
        XCTAssertNil(PairStore.load())
        // Where 0.1.0 put it when the Keychain refused.
        UserDefaults.standard.set(try JSONEncoder().encode(old), forKey: "jarvis.pairing")
        XCTAssertEqual(PairStore.load(), old)
        XCTAssertNil(UserDefaults.standard.data(forKey: "jarvis.pairing"))
        PairStore.clear()
    }

    /// As the server sends it (docs/LINUX_SERVER.md), off and on.
    func testTheTv() throws {
        let decoder = JSONDecoder(); decoder.keyDecodingStrategy = .convertFromSnakeCase
        let on = try decoder.decode(Tv.self, from: Data(#"{"say":"Do you see Server 1?","ok":true,"paired":true,"name":"TV","connected":true,"problem":null,"on":true,"front":"HDMI 2, Server 1","volume":27,"volume_max":100,"muted":false,"active":"server1","active_name":"Server 1","confirmed":false,"controls_active":false,"heard":false,"away_sound":"","inputs":[{"port":1,"computer":"server2","name":"Server 2","seen":true}],"apps":["YouTube"]}"#.utf8))
        XCTAssertEqual(on.activeName, "Server 1"); XCTAssertEqual(on.volume, 27); XCTAssertFalse(on.controlsActive)
        let off = try decoder.decode(Tv.self, from: Data(#"{"say":null,"ok":null,"paired":false,"name":"the TV","connected":false,"problem":"not paired","on":null,"front":null,"volume":null,"volume_max":100,"muted":false,"active":"server2","active_name":"Server 2","confirmed":false,"controls_active":true,"heard":null,"away_sound":"","inputs":[],"apps":[]}"#.utf8))
        XCTAssertNil(off.on)
    }

    func testAddresses() {
        XCTAssertEqual(JarvisLink.parseAddress(" jarvis ")?.port, 47830)
        XCTAssertEqual(JarvisLink.parseAddress("http://jarvis.tail.ts.net:5000/")?.host, "jarvis.tail.ts.net")
        for bad in ["", "a b", "jarvis:0", "jarvis:x", "user@host", "a:1:2"] { XCTAssertNil(JarvisLink.parseAddress(bad), bad) }
    }

    func testTheServersClockIsNotMoved() {
        XCTAssertEqual(Wall.time("2026-12-27T08:00:00"), "8:00 AM")
        XCTAssertEqual(Wall.write(Wall.date("2026-12-27T08:00:00")!), "2026-12-27T08:00")
        XCTAssertEqual(Wall.dayName("2026-12-27T00:10:00", now: "2026-12-26T23:50:00"), "Tomorrow")
    }

    func testSentencesForTheVoice() {
        XCTAssertEqual(Speaker.parts("Yes. Both servers are fine and nothing needs attention today. Server One is at 20 percent."), ["Yes. Both servers are fine and nothing needs attention today.", "Server One is at 20 percent."])
    }
}
