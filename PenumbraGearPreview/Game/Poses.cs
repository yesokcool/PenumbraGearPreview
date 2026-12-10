using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace PenumbraGearPreview.Game;

/// <summary> A looping animation the Try On character can stand (or sit) in. </summary>
internal sealed record Pose(ushort TimelineId, string Name);

/// <summary> Idle poses read from the game's ActionTimeline sheet. </summary>
internal static partial class Poses
{
    private static List<Pose>? all;

    /// <summary> Every pose, starting with the game's own idle (timeline 0). </summary>
    public static IReadOnlyList<Pose> All
        => all ??= Load();

    public static string NameOf(ushort timelineId)
        => All.FirstOrDefault(p => p.TimelineId == timelineId)?.Name ?? $"Animation {timelineId}";

    [GeneratedRegex(@"^emote/(?<kind>pose|j_pose|l_pose|s_pose)(?<n>\d+)_loop$")]
    private static partial Regex PoseKey();

    private static List<Pose> Load()
    {
        var result = new List<Pose> { new(0, "Default idle") };
        try
        {
            var found = new List<(int Group, int Number, Pose Pose)>();
            foreach (var row in Plugin.Data.GetExcelSheet<ActionTimeline>())
            {
                var key   = row.Key.ExtractText();
                var match = PoseKey().Match(key);
                if (!match.Success || row.RowId == 0 || row.RowId > ushort.MaxValue)
                    continue;

                var number = int.Parse(match.Groups["n"].Value) + 1;
                var (group, label) = match.Groups["kind"].Value switch
                {
                    "pose"   => (0, $"Standing idle {number}"),
                    "j_pose" => (1, $"Sitting on the ground {number}"),
                    "s_pose" => (2, $"Sitting in a chair {number}"),
                    _        => (3, $"Lying down {number}"),
                };
                found.Add((group, number, new Pose((ushort)row.RowId, label)));
            }

            // One entry per name: the sheet sometimes has duplicates.
            result.AddRange(found.OrderBy(f => f.Group).ThenBy(f => f.Number)
                .GroupBy(f => f.Pose.Name).Select(g => g.First().Pose));
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not read the pose list.");
        }

        return result;
    }
}
