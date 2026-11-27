using System.Reflection;
using Godot;

namespace EndlessMode;

internal static class ModInfo
{
	public const string Id = "EndlessMode";

	// Kept from the original mod so other mods that look for it (or unpatch it) still find it.
	public const string HarmonyId = "Natsuki.EndlessMode";
}

internal static class Reflect
{
	private const BindingFlags Everything = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	public static FieldInfo? Field(Type type, string name)
	{
		for (Type? current = type; current != null; current = current.BaseType)
		{
			FieldInfo? field = current.GetField(name, Everything);
			if (field != null)
			{
				return field;
			}
		}

		return null;
	}

	public static MethodInfo? PropertySetter(Type type, string name)
	{
		for (Type? current = type; current != null; current = current.BaseType)
		{
			PropertyInfo? property = current.GetProperty(name, Everything);
			MethodInfo? setter = property?.GetSetMethod(nonPublic: true);
			if (setter != null)
			{
				return setter;
			}
		}

		return null;
	}

	public static MethodInfo? Method(Type type, string name, params Type[] parameters)
	{
		for (Type? current = type; current != null; current = current.BaseType)
		{
			MethodInfo? method = current.GetMethod(name, Everything, null, parameters, null);
			if (method != null)
			{
				return method;
			}
		}

		return null;
	}
}

internal static class Frames
{
	public static async Task Wait(int count)
	{
		if (Engine.GetMainLoop() is not SceneTree tree)
		{
			await Task.Yield();
			return;
		}

		for (int i = 0; i < count; i++)
		{
			await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		}
	}
}
