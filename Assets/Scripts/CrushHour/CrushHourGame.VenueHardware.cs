using UnityEngine;

namespace CrushHour
{
    public partial class CrushHourGame
    {
        GameObject gateLeafModel, gatePostModel, barrierModel;

        sealed class GateView
        {
            public Transform leftLeaf, rightLeaf;
            public Renderer leftBeacon, rightBeacon;
            public float span;
            float lastProgress = -1f;

            public void SetProgress(float progress, Material signal)
            {
                // Each half retracts into the fence beside the opening.
                if (progress != lastProgress)
                {
                    float offset = span * (0.25f + 0.5f * progress);
                    leftLeaf.localPosition = Vector3.left * offset;
                    rightLeaf.localPosition = Vector3.right * offset;
                    lastProgress = progress;
                }
                if (leftBeacon.sharedMaterial == signal) return;
                leftBeacon.sharedMaterial = rightBeacon.sharedMaterial = signal;
            }
        }

        GateView BuildGateView(Gate gate, Transform parent)
        {
            if (gateLeafModel == null) gateLeafModel = Resources.Load<GameObject>("VenueHardware/GateLeaf");
            if (gatePostModel == null) gatePostModel = Resources.Load<GameObject>("VenueHardware/GatePost");
            var root = new GameObject(gate.name).transform;
            root.SetParent(parent, false);
            root.localPosition = new Vector3(gate.rect.center.x, 0f, gate.rect.center.y);
            root.localRotation = Quaternion.Euler(0f, gate.rect.height > gate.rect.width ? 90f : 0f, 0f);
            float span = Mathf.Max(gate.rect.width, gate.rect.height);
            var view = new GateView { span = span };
            (view.leftLeaf, view.leftBeacon) = BuildGateHalf(root, span, -1f);
            (view.rightLeaf, view.rightBeacon) = BuildGateHalf(root, span, 1f);
            view.SetProgress(gate.progress, Unlit(GateColor(gate)));
            return view;
        }

        (Transform leaf, Renderer beacon) BuildGateHalf(Transform root, float span, float side)
        {
            var leaf = Instantiate(gateLeafModel, root, false).transform;
            leaf.localScale = new Vector3(span / 6f, 1f, 1f); // the authored leaf is three metres wide
            leaf.localRotation = Quaternion.Euler(0f, side < 0f ? 180f : 0f, 0f);
            float postX = side * (span * 0.5f + 0.24f);
            var post = Instantiate(gatePostModel, root, false).transform;
            post.localPosition = new Vector3(postX, 0f, 0f);
            var lens = AddPart(root, new Vector3(postX, 1.71f, 0f), new Vector3(0.35f, 0.22f, 0.33f), GateClosedColor);
            lens.name = "Gate status beacon";
            return (leaf, lens.GetComponent<Renderer>());
        }

        GameObject BuildBarrierView(int cell, bool runsNorthSouth)
        {
            if (barrierModel == null) barrierModel = Resources.Load<GameObject>("VenueHardware/CrowdBarrier");
            var model = Instantiate(barrierModel, world, false);
            Vector2 centre = FestivalVenue.CellCenter(cell);
            model.transform.localPosition = new Vector3(centre.x, 0f, centre.y);
            model.transform.localRotation = Quaternion.Euler(0f, runsNorthSouth ? 90f : 0f, 0f);
            return model;
        }
    }
}
