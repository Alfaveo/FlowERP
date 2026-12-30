namespace FlowERP;

using System;
using System.Linq;

public static class JournalCorrections
{
    private static readonly (string Key, Func<string> Text)[] Known =
    {
        ("MsgJournalCorrectionOrderImport", () => App.Translations.MsgJournalCorrectionOrderImport),
        ("MsgJournalCorrectionBirthday", () => App.Translations.MsgJournalCorrectionBirthday),
        ("MsgJournalCorrectionPartner", () => App.Translations.MsgJournalCorrectionPartner),
        ("MsgJournalCorrectionPaidReport", () => App.Translations.MsgJournalCorrectionPaidReport),
        ("MsgJournalCorrectionFaktAppPayment", () => App.Translations.MsgJournalCorrectionFaktAppPayment),
        ("MsgJournalCorrectionSupplierFaktApp", () => App.Translations.MsgJournalCorrectionSupplierFaktApp),
        ("MsgJournalCorrectionOfferConfirmed", () => App.Translations.MsgJournalCorrectionOfferConfirmed),
        ("MsgJournalCorrectionOfferDeclined", () => App.Translations.MsgJournalCorrectionOfferDeclined),
        ("MsgJournalCorrectionSupplierLowered", () => App.Translations.MsgJournalCorrectionSupplierLowered),
        ("MsgJournalCorrectionFaktApp", () => App.Translations.MsgJournalCorrectionFaktApp),
        ("MsgJournalCorrectionDraft", () => App.Translations.MsgJournalCorrectionDraft),
        ("MsgJournalCorrectionDaily", () => App.Translations.MsgJournalCorrectionDaily),
        ("MsgJournalCorrectionAiText", () => App.Translations.MsgJournalCorrectionAiText),
        ("MsgJournalCorrectionApi", () => App.Translations.MsgJournalCorrectionApi),
        ("MsgJournalCorrectionAction", () => App.Translations.MsgJournalCorrectionAction),
        ("MsgProposalCostCorrection", () => App.Translations.MsgProposalCostCorrection),
        ("MsgProposalPurposeCorrection", () => App.Translations.MsgProposalPurposeCorrection),
    };

    public static string KeyOf(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text ?? "";
        var known = Known.FirstOrDefault(k => string.Equals(k.Text(), text, StringComparison.Ordinal));
        return known.Key ?? text;
    }

    public static string TextOf(string stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return stored ?? "";
        var known = Known.FirstOrDefault(k => string.Equals(k.Key, stored, StringComparison.Ordinal));
        return known.Key != null ? known.Text() : stored;
    }
}
