namespace SoftInk.Models;

public sealed record GlossaryEntry(
    string Term,
    IReadOnlyList<string> Aliases,
    string Domain,
    string Pos,
    string Phonetic,
    string Zh,
    string EnNote
);
