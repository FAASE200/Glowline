using System.Linq;
using System.Windows;
using Glowline.Localization;

namespace Glowline.Services;

/// <summary>
/// The question asked before a shared .glow that carries videos or fonts (or that
/// could not be antivirus-scanned) is imported. The package has already passed
/// every structural check by the time this is shown.
/// </summary>
public static class ImportConsent
{
    public static bool Ask(GlowPackageService.GlowImportReport report)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current?.MainWindow;
        var antivirus = report.AntivirusChecked ? Loc.T("ImportConsentAvOk") : Loc.T("ImportConsentAvMissing");
        var author = report.Author.Length == 0 ? "?" : report.Author;
        var body = Loc.F("ImportConsentBody", report.Name, author, report.Images, report.Videos, report.Fonts, antivirus);
        var answer = owner is null
            ? MessageBox.Show(body, Loc.T("ImportConsentTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(owner, body, Loc.T("ImportConsentTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }
}
