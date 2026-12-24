using System;

namespace FEMaster.Core
{
    /// <summary>What a material does with heat. All zero = temperature has no effect on it.</summary>
    /// <param name="Conductivity">Heat conductivity.</param>
    /// <param name="Capacity">Heat capacity per volume; 0 = the temperature is steady from the start.</param>
    /// <param name="Expansion">Free strain per degree.</param>
    /// <param name="C1">First constant of the WLF equation, for viscoelastic materials; 0 = relaxation does not depend on temperature.</param>
    /// <param name="C2">Second constant of the WLF equation, in degrees.</param>
    /// <param name="Reference">Temperature at which the relaxation times are given.</param>
    public readonly record struct Thermal(double Conductivity, double Capacity, double Expansion, double C1, double C2, double Reference)
    {
        /// <summary>Relaxation times and the viscosity of the plastic flow are multiplied by this at a temperature: log10 = -C1 (T - Tref) / (C2 + T - Tref).</summary>
        public double Shift(double temperature)
        {
            if (C1 == 0 || C2 == 0) return 1; // not given, or not yet
            double above = temperature - Reference;
            if (!(C2 + above > 0)) throw new InvalidOperationException(
                $"The temperature {temperature:G4} is too low for the WLF equation: it must stay above reference - C2 = {Reference - C2:G4}.");
            return Math.Pow(10, -C1 * above / (C2 + above));
        }
    }
}
