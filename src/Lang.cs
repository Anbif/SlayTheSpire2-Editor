using MegaCrit.Sts2.Core.Localization;

namespace CardCreator;

// Deutsch, wenn das Spiel auf Deutsch steht, sonst Englisch
static class Lang
{
    public static string T(string german, string english) =>
        LocManager.Instance?.Language == "deu" ? german : english;
}
