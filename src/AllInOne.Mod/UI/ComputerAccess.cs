namespace AllInOne.Mod.UI;

internal static class ComputerAccess
{
    public const string Hint = "Откройте компьютер в магазине и нажмите F8.\nДля найма перейдите в раздел «Наём».";

    // Keep the original local CurrentComputer + m_IsOpen path while the game
    // is still populating the interaction and occupant. A backup reference
    // to the furniture alone is never sufficient.
    public static bool Allowed(bool? localInteraction, bool? localOccupant, bool placingOrWatching,
        bool open, bool screenVisible, bool directOpen = false) =>
        !placingOrWatching && localInteraction != false && localOccupant != false &&
        (directOpen || (open && (localInteraction == true || localOccupant == true)) ||
            (localInteraction == true && screenVisible));

    public static bool InHiring(bool active, bool? selected, bool? panelVisible) =>
        active && selected != false && (selected == true || panelVisible != false);
}
