using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using MedCompanion.Services.Agenda;

namespace MedCompanion.Services.Systeme
{
    /// <summary>
    /// Le réveil du matin (PLAN_JOURNEE_COMPAGNON.md, rôle d'Élise) : une tâche planifiée Windows
    /// réveille le PC de sa veille à 8 h 20 les jours de travail et lance Med (« --reveil »), qui
    /// charge ses modèles avant l'arrivée du médecin.
    ///
    /// L'HEURE EST UN CALCUL, JAMAIS UNE LECTURE DU MODÈLE (Élise peut se tromper d'heure en
    /// parlant, constaté par le médecin). Jours de travail (décision du 26/10/2026) : ceux où
    /// l'agenda a des rendez-vous — du lundi au samedi selon les semaines, jamais le dimanche.
    /// Au-delà de ce que l'agenda connaît (il est importé par périodes), repli du lundi au vendredi.
    ///
    /// La tâche ne tourne que dans la session du médecin, sans mot de passe enregistré ; l'écran
    /// reste verrouillé. Un PC éteint (et non en veille) ne peut pas être rallumé ainsi.
    /// </summary>
    public static class ReveilMatin
    {
        public static readonly TimeSpan Heure = new(8, 20, 0);
        public const string NomTache = @"MedCompanion\Réveil du matin";
        public const string Argument = "--reveil";

        private static readonly string Fichier = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MedCompanion", "reveil-matin.json");

        /// <summary>Le prochain réveil après <paramref name="maintenant"/>, sur 14 jours ; null s'il n'y en a pas.</summary>
        public static DateTime? Prochain(DateTime maintenant, AgendaService agenda)
        {
            var settings = AppSettings.Load();
            var etat = agenda.ChargerEtat();
            var rdvs = agenda.Charger(maintenant.Date, maintenant.Date.AddDays(14));
            var dernierJourConnu = new[] { etat.PeriodeFin?.Date ?? DateTime.MinValue,
                                           rdvs.Select(r => r.Debut.Date).DefaultIfEmpty(DateTime.MinValue).Max() }.Max();

            for (var jour = maintenant.Date; jour <= maintenant.Date.AddDays(14); jour = jour.AddDays(1))
            {
                var quand = jour + Heure;
                if (quand <= maintenant) continue;
                if (settings.EstEnVacances(jour)) continue;

                bool travail = jour <= dernierJourConnu
                    ? rdvs.Any(r => r.Debut.Date == jour && !(r.Statut ?? "").Trim().StartsWith("annul", StringComparison.OrdinalIgnoreCase))
                    : jour.DayOfWeek is >= DayOfWeek.Monday and <= DayOfWeek.Friday;
                if (travail) return quand;
            }
            return null;
        }

        /// <summary>
        /// Met la tâche à l'heure du prochain réveil — seulement si elle a changé, la tâche n'est
        /// pas réécrite toutes les 5 minutes. Rend ce qui a été fait, pour la barre d'état.
        /// </summary>
        public static (bool success, string? message) MettreAJour(DateTime maintenant, AgendaService agenda, string executable)
        {
            try
            {
                var prochain = Prochain(maintenant, agenda);
                var dejaProgramme = Lire();
                if (dejaProgramme == prochain && dejaProgramme != null) return (true, null);

                if (prochain == null)
                {
                    Supprimer();
                    return (true, "Réveil du matin : aucun jour de travail dans les 14 prochains jours.");
                }

                var (ok, erreur) = Programmer(prochain.Value, executable);
                if (!ok) return (false, $"Réveil du matin non programmé : {erreur}");
                Ecrire(prochain.Value);
                return (true, $"⏰ Réveil du PC programmé le {prochain.Value:dddd d MMMM à HH'h'mm}.");
            }
            catch (Exception ex)
            {
                return (false, $"Réveil du matin : {ex.Message}");
            }
        }

        /// <summary>Crée ou remplace la tâche : déclenchement unique, réveil du PC, session du médecin.</summary>
        public static (bool success, string? error) Programmer(DateTime quand, string executable)
        {
            var xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>Réveille le PC à 8 h 20 les jours de travail et lance Med (MedCompanion), qui prépare ses modèles avant l'arrivée du médecin. Mise à jour chaque jour par Med ; à supprimer pour arrêter.</Description>
                  </RegistrationInfo>
                  <Triggers>
                    <TimeTrigger>
                      <StartBoundary>{quand:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
                      <Enabled>true</Enabled>
                    </TimeTrigger>
                  </Triggers>
                  <Principals>
                    <Principal id="Author">
                      <LogonType>InteractiveToken</LogonType>
                      <RunLevel>LeastPrivilege</RunLevel>
                    </Principal>
                  </Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <StartWhenAvailable>false</StartWhenAvailable>
                    <WakeToRun>true</WakeToRun>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <AllowStartOnDemand>true</AllowStartOnDemand>
                    <Enabled>true</Enabled>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{SecurityElement.Escape(executable)}</Command>
                      <Arguments>{Argument}</Arguments>
                      <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(executable) ?? "")}</WorkingDirectory>
                    </Exec>
                  </Actions>
                </Task>
                """;

            var temp = Path.Combine(Path.GetTempPath(), "medcompanion-reveil.xml");
            File.WriteAllText(temp, xml, Encoding.Unicode); // schtasks attend de l'UTF-16
            try
            {
                return Schtasks($"/Create /TN \"{NomTache}\" /XML \"{temp}\" /F");
            }
            finally
            {
                try { File.Delete(temp); } catch { }
            }
        }

        public static (bool success, string? error) Supprimer()
        {
            try { if (File.Exists(Fichier)) File.Delete(Fichier); } catch { }
            return Schtasks($"/Delete /TN \"{NomTache}\" /F");
        }

        private static (bool success, string? error) Schtasks(string arguments)
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            var erreur = p.StandardError.ReadToEnd();
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(15000);
            return p.ExitCode == 0 ? (true, null) : (false, erreur.Trim());
        }

        private static DateTime? Lire()
        {
            try { return File.Exists(Fichier) ? JsonSerializer.Deserialize<DateTime>(File.ReadAllText(Fichier)) : null; }
            catch { return null; }
        }

        private static void Ecrire(DateTime quand)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Fichier)!);
            File.WriteAllText(Fichier, JsonSerializer.Serialize(quand));
        }
    }
}
