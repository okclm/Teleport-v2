//using System;

//public class Class1
//{
//	public Class1()
//	{
//	}
//}


using MelonLoader;
using UnityEngine;
using System.Drawing; // Make sure to reference System.Drawing in your project

public class MapGenerator : MelonMod
{
    private const int MapWidth = 1024; // Adjust based on your needs
    private const int MapHeight = 1024;
    string workingDir = @"D:\Users\okclm\Documents\My Coding\The Long Dark\Maps\"; // Hardcoded... change as needed


    public override void OnSceneWasLoaded(int buildIndex, string sceneName)
    {
        if (sceneName == "YourSceneName") // Replace with actual scene name
        {
            GenerateMap();
        }
    }

    private void GenerateMap()
    {
        bool[,] accessibilityMap = new bool[MapWidth, MapHeight];

        GatherColliders(accessibilityMap);

        CreateImage(accessibilityMap);
    }

    private void GatherColliders(bool[,] accessibilityMap)
    {
        Collider[] colliders = GameObject.FindObjectsOfType<Collider>();

        foreach (var collider in colliders)
        {
            if (!collider.isTrigger) // Consider non-trigger colliders as boundaries
            {
                Bounds bounds = collider.bounds;

                // Convert world coordinates to map grid coordinates 
                int startX = Mathf.Max(0, Mathf.FloorToInt(bounds.min.x));
                int startY = Mathf.Max(0, Mathf.FloorToInt(bounds.min.z));
                int endX = Mathf.Min(MapWidth, Mathf.FloorToInt(bounds.max.x));
                int endY = Mathf.Min(MapHeight, Mathf.FloorToInt(bounds.max.z));

                for (int x = startX; x < endX; x++)
                {
                    for (int y = startY; y < endY; y++)
                    {
                        accessibilityMap[x, y] = true; // Mark as accessible
                    }
                }
            }
        }
    }

    private void CreateImage(bool[,] accessibilityMap)
    {
        using (Bitmap bitmap = new Bitmap(MapWidth, MapHeight))
        {
            for (int x = 0; x < MapWidth; x++)
            {
                for (int y = 0; y < MapHeight; y++)
                {
                    Color color = accessibilityMap[x, y] ? Color.Green : Color.Red; // Green for accessible areas
                    bitmap.SetPixel(x, y, color);
                }
            }
            bitmap.Save("path/to/map.png"); // Adjust save path as needed
        }
        MelonLogger.Msg("Map generated and saved to disk.");
    }
}
