using UnityEngine;

namespace CrushHour
{
    public partial class CrushHourGame
    {
        bool TryBuildStadiumLandmark(Landmark landmark, out GameObject view, Transform parent, VenueMap map)
        {
            view = null;
            if (map != VenueMap.CityStadium) return false;

            var rect = landmark.rect;
            string model;
            float yaw = 0f;
            float heightScale = 1f;
            bool festivalEquipment = false;
            switch (landmark.name)
            {
                case "Playing Field": model = "FootballPitch"; break;
                case "North Stand":
                case "South Stand":
                    model = "GrandstandLong";
                    yaw = landmark.name == "North Stand" ? 180f : 0f;
                    heightScale = landmark.height / 2f;
                    break;
                case "East Stand":
                case "West Stand":
                    model = "GrandstandShort";
                    yaw = landmark.name == "East Stand" ? -90f : 90f;
                    heightScale = landmark.height / 2.5f;
                    break;
                case "Club Bar": model = "ClubBar"; yaw = 180f; break;
                case "First Aid": model = "FirstAidPost"; break;
                case "Food Court": model = "FoodTruckBurger"; festivalEquipment = true; break;
                case "Generator": model = "Generator"; festivalEquipment = true; break;
                case "Light Tower": model = "LightTower"; festivalEquipment = true; break;
                default: return false;
            }

            var prefab = festivalEquipment ? FestivalPrefab(model) : Resources.Load<GameObject>("Stadium/" + model);
            if (prefab == null) return false;

            view = new GameObject(landmark.name);
            view.transform.SetParent(parent, false);
            view.transform.localPosition = new Vector3(rect.center.x, 0f, rect.center.y);
            if (festivalEquipment)
            {
                var limits = new Vector3(rect.width - 0.2f, model == "FoodTruckBurger" ? 4f : landmark.height, rect.height - 0.2f);
                FestivalProp(model, view.transform, Vector3.zero, limits, 180f, 1.2f);
            }
            else
            {
                var prop = Instantiate(prefab, view.transform, false).transform;
                prop.name = model;
                view.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
                // Scale the venue's vertical axis; FBX roots can retain an axis-conversion rotation.
                view.transform.localScale = new Vector3(1f, heightScale, 1f);
            }
            return true;
        }
    }
}
