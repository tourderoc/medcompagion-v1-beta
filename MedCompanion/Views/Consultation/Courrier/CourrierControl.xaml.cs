using System.Windows.Controls;
using System.Windows.Input;
using MedCompanion.ViewModels;

namespace MedCompanion.Views.Consultation.Courrier
{
    /// <summary>
    /// La fenêtre Courrier, en surcouche du mode Consultation (PLAN_COURRIERS_CONSULTATION.md).
    /// Tout le comportement est dans <see cref="CourrierViewModel"/> ; ici, seulement Échap.
    /// </summary>
    public partial class CourrierControl : UserControl
    {
        public CourrierControl()
        {
            InitializeComponent();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && DataContext is CourrierViewModel vm && vm.FermerCommand.CanExecute(null))
                {
                    vm.FermerCommand.Execute(null);
                    e.Handled = true;
                }
            };
        }
    }

    /// <summary>Visible si la valeur n'est pas nulle (la ligne « Retoucher » n'a de sens qu'avec un courrier).</summary>
    public class NonNulVisibleConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture)
            => value != null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

        public object ConvertBack(object? value, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture)
            => throw new System.NotSupportedException();
    }
}
