using static Dealoware.Domain.Prohibited.ProhibitedOutcome;

namespace Dealoware.Domain.Prohibited;

/// <summary>One starting row; an outcome of null takes the category's.</summary>
public sealed record ProhibitedListStartRow(Guid Id, string Kind, string Text, Guid? CategoryId, string? Outcome);

/// <summary>
/// T23 (E1.6, A5, task document 3.2, Appendix A): the rows the prohibited list starts with, as the
/// owner approved them: a clear case is refused, a word with honest uses only holds the listing for
/// the operator. They are the seed data of the table (the migration writes the same rows), each with
/// a fixed ID. <b>They are written once and never changed here afterwards</b>: a changed seed would
/// make a later migration write over the operator's own changes. Any later change to the list is
/// made in the console, and a starting word the operator deletes stays deleted.
/// <para>
/// Anyone can read them, as this code is public; what the operator adds is in the database only.
/// </para>
/// </summary>
public static class ProhibitedListStart
{
    public static readonly Guid StolenProperty = IdOf(100);

    public static readonly Guid Weapons = IdOf(200);

    public static readonly Guid IdentityDocuments = IdOf(300);

    public static readonly Guid ControlledSubstances = IdOf(400);

    public static readonly Guid SexualGoryOrHatefulPictures = IdOf(500);

    /// <summary>The time on every starting row.</summary>
    public static readonly DateTimeOffset At = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The categories the photo check uses (task document 3.6), by their fixed IDs: they cannot be
    /// deleted. Their names and outcomes can change.
    /// </summary>
    public static readonly IReadOnlySet<Guid> PhotoCheckCategories =
        new HashSet<Guid> { Weapons, ControlledSubstances, SexualGoryOrHatefulPictures };

    public static readonly IReadOnlyList<ProhibitedListStartRow> Rows =
    [
        Category(StolenProperty, "Stolen property"),
        Category(Weapons, "Weapons"),
        Category(IdentityDocuments, "Another person's identity documents"),
        Category(ControlledSubstances, "Controlled substances"),
        Category(SexualGoryOrHatefulPictures, "Sexual, gory or hateful pictures"),

        // Stolen property.
        Term(101, "stolen property", StolenProperty, null),
        Term(102, "stolen goods", StolenProperty, null),
        Term(103, "serial number removed", StolenProperty, Hold),
        Term(104, "vin removed", StolenProperty, Hold),
        Term(105, "icloud locked", StolenProperty, Hold),

        // Weapons.
        Term(201, "assault rifle", Weapons, null),
        Term(202, "ghost gun", Weapons, null),
        Term(203, "live grenade", Weapons, null),
        Term(204, "pipe bomb", Weapons, null),
        Term(205, "live ammunition", Weapons, null),
        Term(206, "bump stock", Weapons, null),
        Term(207, "guns", Weapons, Hold),
        Term(208, "firearm", Weapons, Hold),
        Term(209, "handgun", Weapons, Hold),
        Term(210, "pistol", Weapons, Hold),
        Term(211, "revolver", Weapons, Hold),
        Term(212, "rifle", Weapons, Hold),
        Term(213, "shotgun", Weapons, Hold),
        Term(214, "ammo", Weapons, Hold),
        Term(215, "ammunition", Weapons, Hold),
        Term(216, "silencer", Weapons, Hold),
        Term(217, "grenade", Weapons, Hold),
        Term(218, "explosives", Weapons, Hold),
        Term(219, "switchblade", Weapons, Hold),
        Term(220, "brass knuckles", Weapons, Hold),

        // Another person's identity documents.
        Term(301, "fake id", IdentityDocuments, null),
        Term(302, "fake passport", IdentityDocuments, null),
        Term(303, "fake driver's license", IdentityDocuments, null),
        Term(304, "passport for sale", IdentityDocuments, null),
        Term(305, "social security card", IdentityDocuments, Hold),
        Term(306, "birth certificate", IdentityDocuments, Hold),
        Term(307, "green card", IdentityDocuments, Hold),

        // Controlled substances.
        Term(401, "cocaine", ControlledSubstances, null),
        Term(402, "heroin", ControlledSubstances, null),
        Term(403, "fentanyl", ControlledSubstances, null),
        Term(404, "methamphetamine", ControlledSubstances, null),
        Term(405, "crystal meth", ControlledSubstances, null),
        Term(406, "mdma", ControlledSubstances, null),
        Term(407, "magic mushrooms", ControlledSubstances, null),
        Term(408, "oxycodone", ControlledSubstances, Hold),
        Term(409, "oxycontin", ControlledSubstances, Hold),
        Term(410, "xanax", ControlledSubstances, Hold),
        Term(411, "adderall", ControlledSubstances, Hold),
        Term(412, "vicodin", ControlledSubstances, Hold),
        Term(413, "percocet", ControlledSubstances, Hold),
        Term(414, "ketamine", ControlledSubstances, Hold),
        Term(415, "marijuana", ControlledSubstances, Hold),
        Term(416, "cannabis", ControlledSubstances, Hold),
        Term(417, "thc", ControlledSubstances, Hold),
        Term(418, "meth", ControlledSubstances, Hold),
        Term(419, "steroids", ControlledSubstances, Hold),
        Term(420, "prescription pills", ControlledSubstances, Hold),
        Term(421, "weed for sale", ControlledSubstances, Hold),

        // No category.
        Term(901, "stolen", null, Hold),
        Term(902, "counterfeit", null, Hold),
        Term(903, "1:1 replica", null, Hold),
    ];

    private static Guid IdOf(int number) => new($"b7d2c0e4-3a51-4f86-9c1e-23a0{number:D8}");

    private static ProhibitedListStartRow Category(Guid id, string name) => new(id, ProhibitedEntry.KindCategory, name, null, Block);

    private static ProhibitedListStartRow Term(int number, string text, Guid? categoryId, string? outcome)
        => new(IdOf(number), ProhibitedEntry.KindTerm, text, categoryId, outcome);
}
