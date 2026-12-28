using System.Globalization;

namespace OpenAvalon.Dialogs.Hosting;

/// <summary>The texts of a dialog that do not come from the program. An ampersand stands before an access key.</summary>
public interface IDialogStrings
{
    string GetCommandText(DialogCommand command);

    string ShowDetails { get; }

    string HideDetails { get; }
}

/// <summary>The texts in the languages below, and in English for the others.</summary>
public sealed class DialogStrings : IDialogStrings
{
    // OK, Cancel, Abort, Retry, Ignore, Yes, No, Close, Help, Try Again, Continue, show and hide the details.
    private static readonly Dictionary<string, string[]> s_texts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = ["OK", "Cancel", "&Abort", "&Retry", "&Ignore", "&Yes", "&No", "&Close", "Help", "&Try Again", "&Continue", "Show &details", "Hide &details"],
        ["cs"] = ["OK", "Storno", "&Přerušit", "&Opakovat", "Přes&kočit", "&Ano", "&Ne", "&Zavřít", "Nápověda", "&Zkusit znovu", "Po&kračovat", "Zobrazit po&drobnosti", "Skrýt po&drobnosti"],
        ["de"] = ["OK", "Abbrechen", "&Abbrechen", "&Wiederholen", "&Ignorieren", "&Ja", "&Nein", "&Schließen", "Hilfe", "&Wiederholen", "W&eiter", "&Details anzeigen", "&Details ausblenden"],
        ["es"] = ["Aceptar", "Cancelar", "&Anular", "&Reintentar", "&Omitir", "&Sí", "&No", "&Cerrar", "Ayuda", "&Reintentar", "&Continuar", "Mostrar &detalles", "Ocultar &detalles"],
        ["fi"] = ["OK", "Peruuta", "&Keskeytä", "&Yritä uudelleen", "&Ohita", "&Kyllä", "&Ei", "&Sulje", "Ohje", "&Yritä uudelleen", "&Jatka", "Näytä &tiedot", "Piilota &tiedot"],
        ["fr"] = ["OK", "Annuler", "&Abandonner", "&Réessayer", "&Ignorer", "&Oui", "&Non", "&Fermer", "Aide", "&Réessayer", "&Continuer", "Afficher les &détails", "Masquer les &détails"],
        ["hu"] = ["OK", "Mégse", "&Megszakítás", "&Újra", "&Kihagyás", "&Igen", "&Nem", "&Bezárás", "Súgó", "&Próbálja újra", "&Folytatás", "&Részletek megjelenítése", "&Részletek elrejtése"],
        ["it"] = ["OK", "Annulla", "&Interrompi", "&Riprova", "I&gnora", "&Sì", "&No", "&Chiudi", "?", "&Riprova", "&Continua", "Mostra &dettagli", "Nascondi &dettagli"],
        ["ja"] = ["OK", "キャンセル", "中止(&A)", "再試行(&R)", "無視(&I)", "はい(&Y)", "いいえ(&N)", "閉じる(&C)", "ヘルプ", "再実行(&T)", "続行(&C)", "詳細の表示(&D)", "詳細の非表示(&D)"],
        ["ko"] = ["확인", "취소", "중단(&A)", "다시 시도(&R)", "무시(&I)", "예(&Y)", "아니요(&N)", "닫기(&C)", "도움말", "다시 시도(&T)", "계속(&C)", "자세히 표시(&D)", "자세히 숨기기(&D)"],
        ["nl"] = ["OK", "Annuleren", "&Afbreken", "&Opnieuw proberen", "&Negeren", "&Ja", "&Nee", "&Sluiten", "Help", "&Opnieuw proberen", "Doo&rgaan", "&Details weergeven", "&Details verbergen"],
        ["no"] = ["OK", "Avbryt", "&Avbryt", "P&røv på nytt", "&Ignorer", "&Ja", "&Nei", "&Lukk", "Hjelp", "&Prøv på nytt", "&Fortsett", "Vis &detaljer", "Skjul &detaljer"],
        ["pl"] = ["OK", "Anuluj", "&Przerwij", "Ponów p&róbę", "&Ignoruj", "&Tak", "&Nie", "&Zamknij", "Pomoc", "&Spróbuj ponownie", "&Kontynuuj", "Pokaż &szczegóły", "Ukryj &szczegóły"],
        ["pt"] = ["OK", "Cancelar", "&Abortar", "&Repetir", "&Ignorar", "&Sim", "&Não", "&Fechar", "Ajuda", "&Tentar novamente", "&Continuar", "Mostrar &detalhes", "Ocultar &detalhes"],
        ["pt-BR"] = ["OK", "Cancelar", "&Anular", "&Repetir", "&Ignorar", "&Sim", "&Não", "&Fechar", "Ajuda", "&Tentar novamente", "&Continuar", "Mostrar &detalhes", "Ocultar &detalhes"],
        ["ro"] = ["OK", "Anulare", "&Abandonare", "&Reîncercare", "&Ignorare", "&Da", "&Nu", "&Închidere", "Ajutor", "&Încercați din nou", "&Continuare", "Afișare de&talii", "Ascundere de&talii"],
        ["ru"] = ["ОК", "Отмена", "Пр&ервать", "П&овтор", "&Пропустить", "&Да", "&Нет", "&Закрыть", "Справка", "П&овторить", "&Продолжить", "Показать по&дробности", "Скрыть по&дробности"],
        ["sv"] = ["OK", "Avbryt", "&Avbryt", "&Försök igen", "&Ignorera", "&Ja", "&Nej", "&Stäng", "Hjälp", "F&örsök igen", "&Fortsätt", "Visa &information", "Dölj &information"],
        ["tr"] = ["Tamam", "İptal", "&Durdur", "&Yeniden Dene", "Y&oksay", "&Evet", "&Hayır", "&Kapat", "Yardım", "&Yeniden Dene", "&Devam", "&Ayrıntıları göster", "&Ayrıntıları gizle"],
        ["zh-Hans"] = ["确定", "取消", "中止(&A)", "重试(&R)", "忽略(&I)", "是(&Y)", "否(&N)", "关闭(&C)", "帮助", "重试(&T)", "继续(&C)", "显示详细信息(&D)", "隐藏详细信息(&D)"],
        ["zh-Hant"] = ["確定", "取消", "中止(&A)", "重試(&R)", "略過(&I)", "是(&Y)", "否(&N)", "關閉(&C)", "說明", "再試一次(&T)", "繼續(&C)", "顯示詳細資料(&D)", "隱藏詳細資料(&D)"],
    };

    private readonly string[] _texts;

    private DialogStrings(string[] texts) => _texts = texts;

    public static DialogStrings ForCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        for (CultureInfo current = culture; current.Name.Length != 0; current = current.Parent)
        {
            // Norwegian is "nb" or "nn" on a system, and .NET has "no" as their parent only on Windows.
            string name = current.Name is "nb" or "nn" ? "no" : current.Name;
            if (s_texts.TryGetValue(name, out string[]? texts)) return new DialogStrings(texts);
        }
        return new DialogStrings(s_texts["en"]);
    }

    public string GetCommandText(DialogCommand command) => command is >= DialogCommand.OK and <= DialogCommand.Continue
        ? _texts[(int)command - 1]
        : throw new ArgumentOutOfRangeException(nameof(command), command, null);

    public string ShowDetails => _texts[11];

    public string HideDetails => _texts[12];
}
