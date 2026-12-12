using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace MedCompanion.Helpers
{
    /// <summary>
    /// Helper pour permettre le binding du FlowDocument dans un RichTextBox
    /// </summary>
    public static class RichTextBoxHelper
    {
        public static readonly DependencyProperty DocumentProperty =
            DependencyProperty.RegisterAttached(
                "Document",
                typeof(FlowDocument),
                typeof(RichTextBoxHelper),
                new PropertyMetadata(null, OnDocumentChanged));

        public static FlowDocument GetDocument(DependencyObject obj)
        {
            return (FlowDocument)obj.GetValue(DocumentProperty);
        }

        public static void SetDocument(DependencyObject obj, FlowDocument value)
        {
            obj.SetValue(DocumentProperty, value);
        }

        private static void OnDocumentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is RichTextBox rtb && e.NewValue is FlowDocument doc)
            {
                // Forcer le rafraîchissement en réinitialisant le document
                rtb.Document = new FlowDocument(); // Réinitialiser d'abord

                // Un FlowDocument ne peut appartenir qu'à UNE RichTextBox. Quand le même contenu est
                // affiché à deux endroits (vue normale et plein écran du dossier), la seconde reçoit
                // une copie : sans cela, « Le document appartient déjà à un autre RichTextBox ».
                var aAfficher = doc.Parent != null && !ReferenceEquals(doc.Parent, rtb) ? Copier(doc) : doc;
                rtb.Document = aAfficher; // Puis assigner le nouveau document

                System.Diagnostics.Debug.WriteLine($"[RichTextBoxHelper] Document mis à jour - Blocks: {doc.Blocks.Count}");
            }
        }

        /// <summary>Copie fidèle (mise en forme comprise) d'un document déjà affiché ailleurs.</summary>
        private static FlowDocument Copier(FlowDocument source)
        {
            var copie = new FlowDocument();
            using var flux = new System.IO.MemoryStream();
            new TextRange(source.ContentStart, source.ContentEnd).Save(flux, DataFormats.XamlPackage);
            flux.Position = 0;
            new TextRange(copie.ContentStart, copie.ContentEnd).Load(flux, DataFormats.XamlPackage);
            return copie;
        }
    }
}
