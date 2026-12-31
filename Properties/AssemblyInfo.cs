using MelonLoader;
using TeleportV2;
using System.Reflection;
using System.Runtime.InteropServices;

//This is a C# comment. Comments have no impact on compilation.

//ModName, ModVersion, ModAuthor, and ModNamespace.ModClassInheritingFromMelonMod all need changed.

[assembly: AssemblyTitle("TeleportV2")]
[assembly: AssemblyCopyright("OKCLM")]

//Version numbers in C# are a set of 1 to 4 positive integers separated by periods.
//Mods typically use 3 numbers. For example: 1.2.1
//The mod version need specified in three places.
[assembly: AssemblyVersion("2.2.2")]
[assembly: AssemblyFileVersion("2.2.2")]
//[assembly: MelonInfo(typeof(SvgTeleportMod), "Teleport", "1.0.0", "OKCLM", null)]
[assembly: MelonInfo(typeof(TeleportMain), "Teleport v2", "2.2.2", "OKCLM", null)]

//This tells MelonLoader that the mod is only for The Long Dark.
[assembly: MelonGame("Hinterland", "TheLongDark")]