using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Config
{
    /// <summary>
    /// The parts of a panel's programming, as they hang under the panel in the Management Client.
    /// The numbers are part of each section's id and must never change.
    /// </summary>
    public enum PanelSection
    {
        KeypadsAndDevices = 1,
        Areas = 2,
        Doors = 3,
        Outputs = 4,
        UserGroups = 5,
        AuthorityLevels = 6,
        Schedules = 7,
    }

    /// <summary>What each section is called, what it holds, and whether it is read from the panel yet.</summary>
    public static class PanelSections
    {
        /// <summary>In the order they are listed under a panel.</summary>
        public static IReadOnlyList<PanelSection> All { get; } = new[]
        {
            PanelSection.KeypadsAndDevices, PanelSection.Areas, PanelSection.Doors, PanelSection.Outputs,
            PanelSection.UserGroups, PanelSection.AuthorityLevels, PanelSection.Schedules,
        };

        public static string Name(PanelSection section)
        {
            switch (section)
            {
                case PanelSection.KeypadsAndDevices: return "Keypads and Devices";
                case PanelSection.Areas: return "Areas";
                case PanelSection.Doors: return "Doors";
                case PanelSection.Outputs: return "Outputs";
                case PanelSection.UserGroups: return "User Groups";
                case PanelSection.AuthorityLevels: return "Authority Levels";
                default: return "Schedules";
            }
        }

        /// <summary>
        /// True for a section that follows the panel as it changes: its areas and points, its doors and
        /// its outputs, which the panel announces. The others are how the panel is set up, which
        /// changes rarely and is read about once an hour.
        /// </summary>
        public static bool IsLive(PanelSection section) =>
            section == PanelSection.Areas || section == PanelSection.Doors || section == PanelSection.Outputs;

        /// <summary>What the section's own page says: what it holds, in a sentence or two.</summary>
        public static string About(PanelSection section)
        {
            switch (section)
            {
                case PanelSection.KeypadsAndDevices:
                    return "The keypads and modules on the panel's device bus that answer it. One that stops answering stays listed and says so. Cameras are chosen on each.";
                case PanelSection.Areas:
                    return "The panel's areas, and under each area its points. They are made here from what the panel reports. Cameras are chosen on each area and point.";
                case PanelSection.Doors:
                    return "The doors the panel controls. Cameras are chosen on each door.";
                case PanelSection.Outputs:
                    return "The panel's outputs. Cameras are chosen on each output.";
                case PanelSection.UserGroups:
                    return "The panel's user groups, and under each group its users. Users that are in no group are under No User Group. Passcodes are never kept or shown.";
                case PanelSection.AuthorityLevels:
                    return "What a user at each authority level may do at the panel.";
                default:
                    return "The schedules that are set up on the panel, and when each runs. What a schedule does when it runs is set in the panel's programming and is not told.";
            }
        }

        /// <summary>What a section's page says about where its contents come from.</summary>
        public static string Status(PanelSection section) => IsLive(section)
            ? "Read from the panel and kept in step with it. Empty when the panel has none."
            : "Read from the panel when it connects and about once an hour after that. Empty when the panel has none, or will not say.";

        /// <summary>The section an id stands for, among a panel's sections, or null when it is none of them.</summary>
        public static PanelSection? Find(Guid panelId, Guid sectionId)
        {
            foreach (PanelSection section in All)
            {
                if (ItemIds.Section(panelId, section) == sectionId) return section;
            }

            return null;
        }
    }
}
