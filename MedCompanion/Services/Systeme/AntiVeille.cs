using System;
using System.Runtime.InteropServices;

namespace MedCompanion.Services.Systeme
{
    /// <summary>
    /// Empêche la mise en veille du PC le temps d'un travail de fond (apprentissage des courriers),
    /// comme le fait un lecteur vidéo. L'écran peut s'éteindre ; l'ordinateur continue.
    ///
    /// On ne touche pas aux réglages d'alimentation : sur le poste (26/10/2026), la veille vient
    /// après 15 minutes d'inactivité, et elle reprend normalement dès que le travail rend la main.
    ///
    /// La demande vaut pour le FIL qui l'a faite : à créer et libérer sur le même fil
    /// (using autour du travail, sur le fil de l'interface).
    /// </summary>
    public sealed class AntiVeille : IDisposable
    {
        [Flags]
        private enum ExecutionState : uint
        {
            Continuous = 0x80000000,
            SystemRequired = 0x00000001,
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern ExecutionState SetThreadExecutionState(ExecutionState esFlags);

        private bool _libere;

        public AntiVeille()
        {
            SetThreadExecutionState(ExecutionState.Continuous | ExecutionState.SystemRequired);
        }

        public void Dispose()
        {
            if (_libere) return;
            _libere = true;
            SetThreadExecutionState(ExecutionState.Continuous);
        }
    }
}
