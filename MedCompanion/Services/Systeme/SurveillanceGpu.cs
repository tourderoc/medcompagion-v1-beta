using System;
using System.Runtime.InteropServices;
using System.Text;

namespace MedCompanion.Services.Systeme
{
    /// <summary>Relevé d'une carte à un instant : null partout où la carte n'a pas répondu.</summary>
    public sealed record ReleveGpu(
        string Nom,
        int?   TemperatureGpu,
        int?   TemperatureMemoire,
        double? Watts,
        long?  VramUtiliseeMo,
        long?  VramTotaleMo);

    /// <summary>
    /// Températures des cartes graphiques, pour les pastilles du bandeau
    /// (PLAN_MED_DEUX_SERVEURS.md, étape 0). Lu par NVML — nvml.dll, livrée avec le pilote NVIDIA —
    /// plutôt qu'en lançant nvidia-smi toutes les cinq secondes. Les cartes sont désignées par leur
    /// UUID, comme pour llama-server et Whisper.
    ///
    /// NVML voit aussi la V100 en mode TCC, invisible du Gestionnaire des tâches. La température
    /// de la mémoire n'existe que sur les cartes à HBM (la V100) : c'est elle qui avait chauffé le
    /// 01/11/2026 ; les GeForce répondent « non pris en charge », d'où le null.
    ///
    /// Aucune exception ne sort d'ici : pas de pilote, carte absente (pile du BIOS, Above 4G
    /// perdu) → null, et la pastille dit « absente ».
    /// </summary>
    public static class SurveillanceGpu
    {
        private static readonly object Verrou = new();
        private static bool _initTentee;
        private static bool _disponible;

        private const int NVML_SUCCESS            = 0;
        private const int NVML_TEMPERATURE_GPU    = 0;
        private const uint NVML_FI_DEV_MEMORY_TEMP = 82;

        /// <summary>Relève la carte d'UUID donné ; null si NVML manque ou si la carte n'est pas vue.</summary>
        public static ReleveGpu? Relever(string? uuid)
        {
            if (string.IsNullOrWhiteSpace(uuid)) return null;

            lock (Verrou)
            {
                if (!Initialiser()) return null;

                try
                {
                    if (nvmlDeviceGetHandleByUUID(uuid.Trim(), out var carte) != NVML_SUCCESS) return null;

                    var nom = new StringBuilder(96);
                    var nomCarte = nvmlDeviceGetName(carte, nom, (uint)nom.Capacity) == NVML_SUCCESS
                        ? nom.ToString() : "?";

                    int? tGpu = nvmlDeviceGetTemperature(carte, NVML_TEMPERATURE_GPU, out var t) == NVML_SUCCESS
                        ? (int)t : null;

                    double? watts = nvmlDeviceGetPowerUsage(carte, out var mw) == NVML_SUCCESS
                        ? mw / 1000.0 : null;

                    long? vramUtil = null, vramTot = null;
                    if (nvmlDeviceGetMemoryInfo(carte, out var mem) == NVML_SUCCESS)
                    {
                        vramUtil = (long)(mem.used  / (1024 * 1024));
                        vramTot  = (long)(mem.total / (1024 * 1024));
                    }

                    return new ReleveGpu(nomCarte, tGpu, TemperatureMemoire(carte), watts, vramUtil, vramTot);
                }
                catch
                {
                    return null;
                }
            }
        }

        private static int? TemperatureMemoire(IntPtr carte)
        {
            // nvmlFieldValue_t (40 octets) passé en octets bruts : la structure à champs superposés
            // revenait en erreur « argument invalide » (essayé le 03/11/2026), les octets bruts non.
            // 0 fieldId · 24 valueType · 28 nvmlReturn · 32 valeur.
            var champ = new byte[40];
            BitConverter.GetBytes(NVML_FI_DEV_MEMORY_TEMP).CopyTo(champ, 0);
            if (nvmlDeviceGetFieldValues(carte, 1, champ) != NVML_SUCCESS) return null;
            if (BitConverter.ToInt32(champ, 28) != NVML_SUCCESS) return null;

            // Le type de la valeur varie selon le pilote : 0 = double, 1 et 5 = entier 32 bits,
            // 2 à 4 = entier 64 bits. Sur la V100 : entier 32 bits.
            double v = BitConverter.ToInt32(champ, 24) switch
            {
                0      => BitConverter.ToDouble(champ, 32),
                1 or 5 => BitConverter.ToUInt32(champ, 32),
                _      => BitConverter.ToInt64(champ, 32)
            };
            return v is > 0 and < 150 ? (int)v : null;
        }

        private static bool Initialiser()
        {
            if (_initTentee) return _disponible;
            _initTentee = true;
            try   { _disponible = nvmlInit_v2() == NVML_SUCCESS; }
            catch { _disponible = false; }   // nvml.dll absente : pas de pilote NVIDIA
            return _disponible;
        }

        // ── NVML ──────────────────────────────────────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory { public ulong total; public ulong free; public ulong used; }

        [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetHandleByUUID(string uuid, out IntPtr device);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFieldValues(IntPtr device, int count, [In, Out] byte[] values);
    }
}
