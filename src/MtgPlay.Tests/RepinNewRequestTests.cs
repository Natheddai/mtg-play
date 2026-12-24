using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Play 0.5.0: the requests of PlayerApi 1.10.0-1.16.0 (engine 0.3.60). One test each, on constructed requests.</summary>
public static partial class Program
{
    private static void RepinNewRequestTests()
    {
        Test("0.5.0 look at the top cards: agents take at most the maximum from the eligible, the page takes and discards", LibraryLook);
        Test("0.5.0 choose a colour or type: agents choose a listed word, the page offers each", ChooseWords);
        Test("0.5.0 alternative cost: agents pay an affordable one, the page marks the other", AlternativeCosts);
        Test("0.5.0 proliferate: agents choose from those listed, the page answers permanents and players", Proliferates);
    }

    private static void LibraryLook()
    {
        var b = new Board();
        var r = new LibraryLookRequest(1, 0, 5, 3, ImmutableArray.Create(901, 902, 903), ImmutableArray.Create(901, 903), 1, true,
            "Look") { CardDefinitions = ImmutableArray.Create("plains", "plains", "plains") };
        for (ulong seed = 0; seed < 20; seed++)
        {
            var a = (LibraryLookResponse)P6Random(r, seed);
            Assert(a.Take.Length <= 1 && a.Take.All(r.Eligible.Contains) && !a.ToGraveyard.Intersect(a.Take).Any(), "random");
        }
        var bot = Ask<LibraryLookResponse>(NewBot(), b, r);
        Assert(bot.Take.SequenceEqual(new[] { 901 }) && bot.ToGraveyard.IsEmpty, "bot");
        var p = P6Prompt(r, b.View());
        Eq(p.GetProperty("mode").GetString(), "look", "mode");
        Eq(p.GetProperty("eligible").GetArrayLength(), 2, "eligible");
        var page = P6Answer<LibraryLookResponse>(r, new[] { 2 }, new[] { new[] { 1 } });
        Assert(page.Take.SequenceEqual(new[] { 903 }) && page.ToGraveyard.SequenceEqual(new[] { 902 }), "page");
    }

    private static void ChooseWords()
    {
        var b = new Board();
        b.Add("devoted_retainer", 0);
        var r = new ChooseWordRequest(1, 0, 1, "creatureType", ImmutableArray.Create("Advisor", "Human", "Zombie"), "Choose a type");
        for (ulong seed = 0; seed < 20; seed++) Assert(r.Options.Contains(((ChooseWordResponse)P6Random(r, seed)).Choice), "random");
        Eq(Ask<ChooseWordResponse>(NewBot(), b, r).Choice, "Human", "bot takes its own creatures' type");
        Eq(P6Prompt(r, b.View()).GetProperty("options").GetArrayLength(), 3, "page options");
        Eq(P6Answer<ChooseWordResponse>(r, new[] { 2 }).Choice, "Zombie", "page");
    }

    private static void AlternativeCosts()
    {
        var b = new Board();
        var two = ManaCost.Parse("{2}");
        var r = new AlternativeCostRequest(1, 0, 5, 0, ImmutableArray.Create(
            new AlternativeCostOption("free", ManaCost.Parse("{0}"), true, null), new AlternativeCostOption("printed", two, false, null)));
        for (ulong seed = 0; seed < 10; seed++) Eq(((AlternativeCostResponse)P6Random(r, seed)).OptionIndex, 0, "random");
        Eq(Ask<AlternativeCostResponse>(NewBot(), b, r).OptionIndex, 0, "bot");
        var options = P6Prompt(r, b.View()).GetProperty("options");
        Eq(options[0].GetProperty("label").GetString(), "Pay nothing", "label");
        Assert(!options[1].GetProperty("affordable").GetBoolean(), "marked");
        Eq(P6Answer<AlternativeCostResponse>(r, new[] { 0 }).OptionIndex, 0, "page");
    }

    private static void Proliferates()
    {
        var b = new Board();
        var mine = b.Add("devoted_retainer", 0).ObjectId;
        var theirs = b.Add("devoted_retainer", 1).ObjectId;
        var r = new ProliferateRequest(1, 0, 5, ImmutableArray.Create(mine, theirs), ImmutableArray.Create(0, 2), "Proliferate");
        var bot = Ask<ProliferateResponse>(NewBot(), b, r);
        Assert(bot.Permanents.SequenceEqual(new[] { mine }) && bot.Players.SequenceEqual(new[] { 2 }), "bot");
        var random = (ProliferateResponse)P6Random(r);
        Assert(random.Permanents.All(r.Permanents.Contains) && random.Players.All(r.Players.Contains), "random");
        var p = P6Prompt(r, b.View());
        Eq(p.GetProperty("options").GetArrayLength(), 4, "page options");
        var page = P6Answer<ProliferateResponse>(r, new[] { 1, 3 });
        Assert(page.Permanents.SequenceEqual(new[] { theirs }) && page.Players.SequenceEqual(new[] { 2 }), "page");
    }
}
