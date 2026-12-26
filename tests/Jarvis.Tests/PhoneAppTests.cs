using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;
using Jarvis.Core.Phone;
using Jarvis.Core.Vision;

namespace Jarvis.Tests;

/// <summary>What the iPhone app's forms may put into the agenda, and how its history is divided.</summary>
internal static class PhoneAppTests
{
    public static void Add(TestRunner t)
    {
        var now = new DateTime(2026, 12, 26, 20, 0, 0); // a Saturday
        static JsonObject O(string json) => (JsonObject)JsonNode.Parse(json)!;

        t.Test("phone forms: a time that has passed is refused, one that comes back moves to its next time", () =>
        {
            t.Equal(new DateTime(2026, 12, 27, 8, 0, 0), PhoneForms.When(O("""{"at":"2026-12-27T08:00"}"""), now, out _)!.Value.Due);
            t.True(PhoneForms.When(O("""{"at":"2026-12-26T19:59"}"""), now, out var past) is null && past.Length > 0);
            t.True(PhoneForms.When(O("""{"at":"tomorrow"}"""), now, out _) is null);
            t.Equal(new DateTime(2026, 12, 27, 8, 0, 0), PhoneForms.When(O("""{"at":"2026-12-26T08:00","days":[0,1,2,3,4]}"""), now, out _)!.Value.Due);
            t.Equal(new DateTime(2026, 12, 26, 21, 0, 0), PhoneForms.When(O("""{"at":"2026-12-26T21:00","days":[6]}"""), now, out _)!.Value.Due);
            t.Equal(new DateTime(2027, 1, 1, 9, 0, 0), PhoneForms.When(O("""{"at":"2026-12-26T09:00","month_day":1}"""), now, out _)!.Value.Due);
            t.True(PhoneForms.When(O("""{"at":"2026-12-26T19:00","minutes":120}"""), now, out _) is var (due, every) && due == new DateTime(2026, 12, 26, 21, 0, 0) && every!.Minutes == 120);
            t.True(PhoneForms.When(O("""{"at":"2026-12-27T08:00","minutes":1}"""), now, out _) is null);
            t.True(PhoneForms.When(O("""{"at":"2026-12-27T08:00","days":[9]}"""), now, out _) is null);
        });

        t.Test("phone forms: an alert needs a known machine, a measurement and a possible limit", () =>
        {
            string? Name(string id) => id == "server1" ? "Server One" : null;
            t.Equal("RAM above 85 percent on Server One", PhoneForms.Rule(O("""{"device":"server1","metric":"memory","value":85,"minutes":5}"""), Name, out _)!.Say);
            foreach (var bad in new[] { """{"device":"x","metric":"memory","value":85,"minutes":5}""", """{"device":"server1","metric":"mood","value":85,"minutes":5}""", """{"device":"server1","metric":"cpu","value":110,"minutes":5}""", """{"device":"server1","metric":"cpu","value":80,"minutes":0}""" })
                t.True(PhoneForms.Rule(O(bad), Name, out var why) is null && why.Length > 0, bad);
        });

        t.Test("phone history: conversations end after half an hour of silence, and a search brings them back whole", () =>
        {
            PastTurn[] turns = [new(now, "how are my servers", "All fine."), new(now.AddMinutes(10), "and the weather", "Sunny."), new(now.AddHours(2), "وش الجو", "صحو")];
            var all = PhoneSession.From(turns, "", 10);
            t.Equal(2, all.Count);
            t.Equal("وش الجو", all[0].Turns[0].Said);
            t.Equal(2, PhoneSession.From(turns, "sunny SERVERS", 10).Single().Turns.Count);
            t.Equal(0, PhoneSession.From(turns, "bananas", 10).Count);
        });

        t.Test("phone vision: the app's questions keep their kind, and words can't switch the camera", () =>
        {
            t.Equal(LookKind.Read, VisionTalk.ForPhone("read", "").Kind);
            t.Equal(LookKind.SeeMe, VisionTalk.ForPhone("ask", "can you see me?").Kind);
            t.Equal(LookKind.Look, VisionTalk.ForPhone("ask", "switch to the desk camera").Kind);
            t.Equal(LookKind.Look, VisionTalk.ForPhone("ask", "is the lamp on?").Kind);
        });
    }
}
