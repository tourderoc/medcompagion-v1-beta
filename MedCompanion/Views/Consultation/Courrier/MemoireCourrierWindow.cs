using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MedCompanion.Services.Courriers;

namespace MedCompanion.Views.Consultation.Courrier
{
    /// <summary>
    /// La mémoire courrier, lisible et corrigeable (PLAN_COURRIERS_CONSULTATION.md, étape 5) :
    /// les règles par destinataire, une ✕ pour en barrer une (elle ne reviendra pas), le retour
    /// à la version précédente, le journal soir après soir, et « Apprendre maintenant ».
    /// </summary>
    public class MemoireCourrierWindow : Window
    {
        private readonly MemoireCourrierService _memoire;
        private readonly Func<Task<(bool success, string? resume, string? error)>>? _apprendre;
        private readonly ComboBox _destinataires = new() { FontSize = 13, Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly StackPanel _regles = new();
        private readonly TextBox _journal = new()
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = 11.5, Height = 170, Padding = new Thickness(6), Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFC, 0xFC))
        };
        private readonly TextBlock _attente = new() { FontSize = 12, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
        private readonly Button _boutonApprendre = new() { Content = "🧠 Apprendre maintenant", Padding = new Thickness(12, 5, 12, 5) };

        public MemoireCourrierWindow(MemoireCourrierService memoire, Func<Task<(bool success, string? resume, string? error)>>? apprendre)
        {
            _memoire = memoire;
            _apprendre = apprendre;
            Title = "Mémoire courrier";
            Width = 820;
            Height = 760;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));

            foreach (var d in Destinataires.Tous.Where(d => d.Cle != Destinataires.CleAutre))
                _destinataires.Items.Add(new ComboBoxItem { Content = d.Libelle, Tag = d.Cle });
            _destinataires.SelectionChanged += (_, _) => AfficherRegles();

            var pile = new StackPanel { Margin = new Thickness(18) };
            pile.Children.Add(new TextBlock
            {
                Text = "Ce que Med a appris de vos courriers notés, destinataire par destinataire. Il le relit à chaque courrier " +
                       "personnalisé. Une ✕ barre une règle : elle ne reviendra pas. Aucune règle ne contient de fait de patient.",
                TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0x5D, 0x6D, 0x7E)),
                Margin = new Thickness(0, 0, 0, 12)
            });

            var ligne = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var precedente = new Button { Content = "↶ Version précédente", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
            precedente.Click += (_, _) =>
            {
                if (Cle() is not { } cle) return;
                if (MessageBox.Show("Revenir à la fiche d'avant la dernière mise à jour ?", "Mémoire courrier",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (!_memoire.RevenirVersionPrecedente(cle))
                    MessageBox.Show("Pas de version précédente pour ce destinataire.", "Mémoire courrier");
                Rafraichir();
            };
            DockPanel.SetDock(precedente, Dock.Right);
            ligne.Children.Add(precedente);
            ligne.Children.Add(_destinataires);
            pile.Children.Add(ligne);

            pile.Children.Add(new Border
            {
                Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xE2, 0xEC)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), MinHeight = 200,
                Child = _regles
            });

            var zoneApprendre = new DockPanel { Margin = new Thickness(0, 14, 0, 6) };
            _boutonApprendre.IsEnabled = _apprendre != null;
            _boutonApprendre.Click += async (_, _) =>
            {
                if (_apprendre == null) return;
                _boutonApprendre.IsEnabled = false;
                _attente.Text = "⏳ Apprentissage en cours… (quelques minutes ; le PC ne se mettra pas en veille)";
                var (ok, resume, erreur) = await _apprendre();
                _attente.Text = ok ? $"✅ Fait{(resume != null ? " — " + resume : " : rien de nouveau à apprendre")}." : $"⚠️ {erreur}";
                _boutonApprendre.IsEnabled = true;
                Rafraichir(garderMessage: true);
            };
            DockPanel.SetDock(_boutonApprendre, Dock.Right);
            zoneApprendre.Children.Add(_boutonApprendre);
            zoneApprendre.Children.Add(_attente);
            pile.Children.Add(zoneApprendre);

            pile.Children.Add(new TextBlock { Text = "JOURNAL", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.SlateGray, Margin = new Thickness(0, 8, 0, 4) });
            pile.Children.Add(_journal);

            Content = new ScrollViewer { Content = pile, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _destinataires.SelectedIndex = 0;
            Rafraichir();
        }

        private string? Cle() => (_destinataires.SelectedItem as ComboBoxItem)?.Tag as string;

        private void Rafraichir(bool garderMessage = false)
        {
            // Le nombre de règles à côté de chaque destinataire.
            foreach (ComboBoxItem item in _destinataires.Items)
            {
                var cle = (string)item.Tag;
                var n = _memoire.Regles(cle).Count;
                var libelle = Destinataires.Tous.First(d => d.Cle == cle).Libelle;
                item.Content = n > 0 ? $"{libelle}  ({n} règle{(n > 1 ? "s" : "")})" : libelle;
            }
            AfficherRegles();

            var attente = _memoire.AApprendre();
            var nb = attente.Sum(g => g.Value.Count);
            if (!garderMessage)
                _attente.Text = nb == 0
                    ? "Rien en attente : tous les courriers notés ont été appris."
                    : $"{nb} courrier{(nb > 1 ? "s" : "")} noté{(nb > 1 ? "s" : "")} en attente — appris ce soir, consultations finies, ou maintenant.";

            var journal = _memoire.Journal().Replace("\r", "").Split('\n');
            _journal.Text = string.Join("\n", journal.Reverse().SkipWhile(string.IsNullOrWhiteSpace).Take(80));
        }

        private void AfficherRegles()
        {
            _regles.Children.Clear();
            if (Cle() is not { } cle) return;
            var regles = _memoire.Regles(cle);
            if (regles.Count == 0)
            {
                _regles.Children.Add(new TextBlock
                {
                    Text = "Pas encore de règle pour ce destinataire : notez quelques courriers personnalisés.",
                    FontStyle = FontStyles.Italic, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap
                });
                return;
            }
            foreach (var regle in regles)
            {
                var l = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var barrer = new Button
                {
                    Content = "✕", Width = 26, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand,
                    Background = Brushes.White, Foreground = Brushes.IndianRed, ToolTip = "Barrer cette règle : elle ne reviendra pas"
                };
                var r = regle;
                barrer.Click += (_, _) =>
                {
                    if (MessageBox.Show($"Barrer cette règle ?\n\n{r.TrimStart('-', ' ')}\n\nMed ne l'écrira plus.", "Mémoire courrier",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    _memoire.Barrer(cle, r);
                    Rafraichir();
                };
                DockPanel.SetDock(barrer, Dock.Right);
                l.Children.Add(barrer);
                l.Children.Add(new TextBlock { Text = "• " + r.TrimStart('-', ' '), TextWrapping = TextWrapping.Wrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
                _regles.Children.Add(l);
            }
        }
    }
}
