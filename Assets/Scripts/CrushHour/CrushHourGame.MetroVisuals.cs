using UnityEngine;

namespace CrushHour
{
    public partial class CrushHourGame
    {
        bool TryBuildMetroLandmark(Landmark landmark, out GameObject view, Transform parent, VenueMap map)
        {
            view = null;
            if (map != VenueMap.MetroConcourse) return false;
            string model = landmark.name switch
            {
                "Trackbed" => "Trackbed",
                "Metro Train" => "MetroTrain",
                "Ticket Machines" => "TicketMachines",
                "Food Court" => "FoodHall",
                "Station Cafe" => "StationCafe",
                "Newsstand" => "Newsstand",
                "Control Room" => "StationControl",
                "Generator" => "Generator",
                "Light Tower" => "LightTower",
                _ => null
            };
            if (model == null) return false;

            bool sharedEquipment = model == "Generator" || model == "LightTower";
            var prefab = sharedEquipment ? FestivalPrefab(model) : Resources.Load<GameObject>("Metro/" + model);
            if (prefab == null) return false;

            view = new GameObject(landmark.name);
            var root = view.transform;
            root.SetParent(parent, false);
            root.localPosition = new Vector3(landmark.rect.center.x, 0f, landmark.rect.center.y);
            if (sharedEquipment)
            {
                float height = model == "LightTower" ? 6f : 2f;
                FestivalProp(model, root, Vector3.zero, new Vector3(landmark.rect.width - 0.2f, height,
                    landmark.rect.height - 0.2f), 180f);
            }
            else
            {
                // The rail segments and carriages have different lengths. Only stretch along the track.
                if (model == "Trackbed" || model == "MetroTrain")
                    root.localScale = new Vector3(landmark.rect.width / 16f, 1f, 1f);
                var art = Instantiate(prefab, root, false);
                art.name = model;
            }
            return true;
        }
    }
}
