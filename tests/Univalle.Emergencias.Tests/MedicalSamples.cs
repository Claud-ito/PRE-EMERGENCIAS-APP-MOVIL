using Univalle.Emergencias.Contracts.Medical;

namespace Univalle.Emergencias.Tests;

internal static class MedicalSamples
{
    /// <summary>Ficha de ensayo con datos ficticios.</summary>
    internal static InjuryRecordInput Input() => new(
        "Persona de ensayo", InjuryRecordLimits.NotApplicableCareer, 22, InjuryDamageLevel.Leve,
        "Contusión", "Golpe leve en el antebrazo izquierdo.", InjuryCareType.Externa);
}
