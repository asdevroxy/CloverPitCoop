using System.Text;
using UnityEngine;

namespace CloverPitCoop
{
    internal static class RoomDebug
    {
        public static void DumpRoom()
        {
            GameObject room = GameObject.Find("Room");
            if (room == null) { Plugin.Log.LogInfo("DumpRoom: no Room in scene."); return; }
            var sb = new StringBuilder("=== Co-op room dump (world positions) ===\n");
            Dump(room.transform, 0, sb, 4);
            CameraController cam = CameraController.instance;
            if (cam != null) { sb.AppendLine("--- CameraController anchors"); Dump(cam.transform, 0, sb, 1); }
            if (PlayerScript.instanceP1 != null) sb.AppendLine("Player P1 at " + PlayerScript.instanceP1.transform.position.ToString("F2"));
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static void Dump(Transform t, int depth, StringBuilder sb, int maxDepth)
        {
            sb.Append(' ', depth * 2).Append(t.name)
              .Append(t.gameObject.activeInHierarchy ? "" : " [inactive]")
              .Append("  pos=").Append(t.position.ToString("F2"))
              .Append(" yaw=").Append(t.eulerAngles.y.ToString("F0"));
            var r = t.GetComponent<Renderer>();
            if (r != null) sb.Append(" bounds c=").Append(r.bounds.center.ToString("F2")).Append(" size=").Append(r.bounds.size.ToString("F2"));
            sb.AppendLine();
            if (depth >= maxDepth) return;
            for (int i = 0; i < t.childCount; i++) Dump(t.GetChild(i), depth + 1, sb, maxDepth);
        }
    }
}
