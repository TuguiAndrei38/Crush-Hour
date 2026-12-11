using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    public enum VenueMap { SummerFestival = 0, CityStadium = 1, MetroConcourse = 2 }

    /// <summary>A playable venue, shared by the menu and the generated map.</summary>
    public sealed class MapDefinition
    {
        public VenueMap Id { get; }
        public string Title { get; }
        public string Description { get; }

        public MapDefinition(VenueMap id, string title, string description)
        {
            Id = id;
            Title = title;
            Description = description;
        }
    }

    public static class MapCatalog
    {
        public static IReadOnlyList<MapDefinition> Maps { get; } = Array.AsReadOnly(new[]
        {
            new MapDefinition(VenueMap.SummerFestival, "Summer Music Festival",
                "Guide fans past stages, food stalls and light towers to the emergency gates."),
            new MapDefinition(VenueMap.CityStadium, "City Stadium",
                "Clear the stands and concourse around the pitch through the stadium's exit lanes."),
            new MapDefinition(VenueMap.MetroConcourse, "Metro Concourse",
                "Lead commuters around platforms, kiosks and crowded concourse bottlenecks."),
        });

        public static VenueMap Normalize(VenueMap map) => (VenueMap)Mathf.Clamp((int)map, 0, Maps.Count - 1);

        public static MapDefinition Get(VenueMap map) => Maps[(int)Normalize(map)];
    }

    /// <summary>
    /// Best results for each map and difficulty, kept in the career file (<see cref="Career"/>). Every map is available
    /// from the start. (Until week 10 these were PlayerPrefs keys; the career imports them once.)
    /// </summary>
    public static class MapProgress
    {
        public static int GetStars(VenueMap map, Difficulty difficulty) => Career.Stars(map, difficulty);

        /// <summary>Returns zero until the first round; recorded scores may be negative.</summary>
        public static int GetBestScore(VenueMap map, Difficulty difficulty) => Career.BestScore(map, difficulty);
    }
}
