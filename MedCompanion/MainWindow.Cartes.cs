using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MedCompanion.Services.LLM;
using MedCompanion.Services.Systeme;

namespace MedCompanion;

/// <summary>
/// Pastilles des cartes graphiques dans le bandeau (PLAN_MED_DEUX_SERVEURS.md, étape 0) : pour
/// chaque carte qui porte un moteur, l'état du moteur et la température, relues toutes les 5 s.
/// Demandé par le médecin le 03/11/2026 pour surveiller le matériel en temps réel.
///
/// Chaque pastille suit SON serveur. En mode un seul serveur, la pastille V100 dit seulement si
/// la carte est vue et si elle chauffe.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _minuterieCartes;
    private ReleveGpu? _releve5060;
    private ReleveGpu? _releveV100;
    private bool _releveEnCours;

    private static readonly Color CouleurTempOk      = Color.FromRgb(39, 174, 96);
    private static readonly Color CouleurTempChaude  = Color.FromRgb(230, 126, 34);
    private static readonly Color CouleurTempAlerte  = Color.FromRgb(231, 76, 60);
    private static readonly Color CouleurCarteLibre  = Color.FromRgb(93, 173, 226);

    /// <summary>Seuils des couleurs ; 85 °C est le seuil d'arrêt des essais de la V100.</summary>
    private const int SeuilTempChaude = 70;
    private const int SeuilTempAlerte = 85;

    private void DemarrerSurveillanceCartes()
    {
        PastilleV100.Visibility = string.IsNullOrWhiteSpace(_settings.LlamaCppV100GpuUuid)
            ? Visibility.Collapsed : Visibility.Visible;

        _minuterieCartes = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _minuterieCartes.Tick += async (_, _) => await RelireCartesAsync();
        _minuterieCartes.Start();
        _ = RelireCartesAsync();
    }

    private async Task RelireCartesAsync()
    {
        if (_releveEnCours) return;
        _releveEnCours = true;
        try
        {
            var uuid5060 = _settings.LlamaCppGpuUuid;
            var uuidV100 = _settings.LlamaCppV100GpuUuid;
            (_releve5060, _releveV100) = await Task.Run(() =>
                (SurveillanceGpu.Relever(uuid5060), SurveillanceGpu.Relever(uuidV100)));
            AfficherPastillesCartes();
        }
        finally { _releveEnCours = false; }
    }

    /// <summary>Appelé à chaque relevé et à chaque changement d'état du moteur.</summary>
    private void AfficherPastillesCartes()
    {
        if (_minuterieCartes == null) return;

        var principal = LlamaCppServerManager.Principal;
        var (c5060, l5060, m5060) = EtatServeur(principal);
        RemplirPastille(Pastille5060, Pastille5060Etat, Pastille5060Texte, Pastille5060Temp,
            _releve5060, "5060 Ti" + m5060, c5060, l5060);

        if (PastilleV100.Visibility != Visibility.Visible) return;

        // V100 sans serveur : mode un seul serveur (bouton de secours LlamaCppDeuxServeurs).
        if (LlamaCppServerManager.V100 is { } v100)
        {
            var (cV100, lV100, mV100) = EtatServeur(v100);
            RemplirPastille(PastilleV100, PastilleV100Etat, PastilleV100Texte, PastilleV100Temp,
                _releveV100, "V100" + mV100, cV100, lV100);
        }
        else
        {
            RemplirPastille(PastilleV100, PastilleV100Etat, PastilleV100Texte, PastilleV100Temp,
                _releveV100, "V100", CouleurCarteLibre,
                "Moteur : aucun — mode un seul serveur (réglage LlamaCppDeuxServeurs).");
        }
    }

    /// <summary>Couleur du point, ligne d'infobulle et nom court du modèle d'un serveur.</summary>
    private (Color couleur, string ligne, string modele) EtatServeur(LlamaCppServeur serveur)
    {
        var profil = serveur.RunningProfile;
        var (couleur, libelle) = serveur.Etat switch
        {
            EtatMoteurLlm.Chargement => (CouleurChargement, "chargement"),
            EtatMoteurLlm.Pret       => (CouleurPret,       "prêt"),
            EtatMoteurLlm.Genere     => (CouleurPret,       "génère"),
            EtatMoteurLlm.Erreur     => (CouleurErreur,     "erreur"),
            _                        => (CouleurArrete,     "en veille")
        };

        var modele = profil == null || serveur.Etat is EtatMoteurLlm.Chargement or EtatMoteurLlm.Erreur
            ? "" : " · " + profil.ShortName.Split(' ')[0];

        var ligne = $"Moteur : {libelle}{(profil == null ? "" : $" ({profil.ShortName})")}";
        if (serveur.Etat is EtatMoteurLlm.Chargement or EtatMoteurLlm.Erreur or EtatMoteurLlm.Arrete)
            ligne += $"\n{serveur.EtatMessage}";
        return (couleur, ligne, modele);
    }

    private void RemplirPastille(FrameworkElement pastille, System.Windows.Shapes.Ellipse point,
        System.Windows.Controls.TextBlock texte, System.Windows.Controls.TextBlock temp,
        ReleveGpu? releve, string libelle, Color couleurEtat, string ligneMoteur)
    {
        texte.Text = libelle;

        if (releve == null)
        {
            point.Fill       = new SolidColorBrush(CouleurErreur);
            temp.Text        = "absente";
            temp.Foreground  = new SolidColorBrush(CouleurErreur);
            pastille.ToolTip = "Carte non vue par le pilote NVIDIA.\n" +
                               "Après un arrêt : vérifier Above 4G dans le BIOS (pile CR2032).";
            return;
        }

        point.Fill = new SolidColorBrush(couleurEtat);

        var pire = Math.Max(releve.TemperatureGpu ?? 0, releve.TemperatureMemoire ?? 0);
        temp.Foreground = new SolidColorBrush(pire >= SeuilTempAlerte ? CouleurTempAlerte
                                            : pire >= SeuilTempChaude ? CouleurTempChaude
                                            : CouleurTempOk);
        temp.Text = releve.TemperatureGpu is int t ? $"{t}°" : "—";
        if (releve.TemperatureMemoire is int tm) temp.Text += $" · mém. {tm}°";

        var lignes = $"{releve.Nom}\n{ligneMoteur}\n" +
                     $"Température GPU : {(releve.TemperatureGpu is int g ? $"{g} °C" : "—")}";
        if (releve.TemperatureMemoire is int m) lignes += $"\nTempérature mémoire (HBM) : {m} °C";
        if (releve.Watts is double w)          lignes += $"\nConsommation : {w:0} W";
        if (releve.VramUtiliseeMo is long u && releve.VramTotaleMo is long tot)
            lignes += $"\nMémoire : {u / 1024.0:0.0} / {tot / 1024.0:0.0} Go";
        lignes += $"\n\nVert < {SeuilTempChaude} °C · orange < {SeuilTempAlerte} °C · rouge au-delà";
        pastille.ToolTip = lignes;
    }
}
