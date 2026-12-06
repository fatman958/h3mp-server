using System;
using System.Collections.Generic;

namespace BepInEx
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class BepInPlugin : Attribute
    {
        public BepInPlugin(string id, string name, string version) { }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class BepInDependency : Attribute
    {
        public enum DependencyFlags { HardDependency }
        public BepInDependency(string id, DependencyFlags flags) { }
    }

    public class BaseUnityPlugin
    {
        public Log Logger { get; } = new Log();
        public Configuration.ConfigFile Config { get; } = new Configuration.ConfigFile();
    }

    public sealed class Log
    {
        public readonly List<string> Warnings = new List<string>();
        public void LogWarning(string message) => Warnings.Add(message);
        public void LogInfo(string message) { }
    }

}

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarmonyPatch : Attribute
    {
        public HarmonyPatch(Type type, string method) { }
    }

    public sealed class Harmony
    {
        public Harmony(string id) { }
        public void PatchAll(System.Reflection.Assembly assembly) { }
        public void UnpatchSelf() { }
    }
}

namespace BepInEx.Configuration
{
    public sealed class ConfigEntry<T>
    {
        public T Value { get; set; }
        public ConfigEntry(T value) { Value = value; }
    }

    public sealed class ConfigFile
    {
        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, string description)
            => new ConfigEntry<T>(defaultValue);
    }
}

namespace FistVR
{
    public class PlayerBody
    {
        public int GetPlayerIFF() => 0;
    }
    public static class GM
    {
        public static PlayerBody CurrentPlayerBody { get; } = new PlayerBody();
    }
    public class FVRFireArmAttachment
    {
        public object AttachmentInterface;
    }

    public class LaserLightAttachment
    {
        public List<object> Settings = new List<object> { new object(), new object(), new object() };
        public List<object> ColorSettings = new List<object> { new object(), new object() };
        public float[] ZeroDistanceValues = new float[3];
        public int SettingsIndex, ColorSettingsIndex, ZeroDistanceIndex;
        public bool UsesInteractionHeldToggle;
        public int UpdateCount;
        public void UpdateParams() => UpdateCount++;
    }
}

namespace H3MP.Tracking
{
    using FistVR;

    public class TrackedItemData
    {
        public byte[] data;
    }

    public class TrackedItem
    {
        public delegate bool UpdateData();
        public delegate bool UpdateDataWithGiven(byte[] data);
        public delegate void UpdateAttachmentInterface(FVRFireArmAttachment attachment, ref bool modified);
        public delegate void UpdateAttachmentInterfaceWithGiven(FVRFireArmAttachment attachment, byte[] data, ref bool modified);

        public object dataObject;
        public TrackedItemData itemData = new TrackedItemData();
        public UpdateData updateFunc;
        public UpdateDataWithGiven updateGivenFunc;
        public UpdateAttachmentInterface attachmentInterfaceUpdateFunc;
        public UpdateAttachmentInterfaceWithGiven attachmentInterfaceUpdateGivenFunc;
        public int attachmentInterfaceDataSize;

        public TrackedItem(FVRFireArmAttachment attachment)
        {
            dataObject = attachment;
            updateFunc = UpdateAttachment;
            updateGivenFunc = UpdateGivenAttachment;
        }

        private bool UpdateAttachment()
        {
            bool modified = itemData.data == null;
            if (modified) itemData.data = new byte[17 + attachmentInterfaceDataSize];
            attachmentInterfaceUpdateFunc?.Invoke((FVRFireArmAttachment)dataObject, ref modified);
            return modified;
        }

        private bool UpdateGivenAttachment(byte[] data)
        {
            bool modified = false;
            attachmentInterfaceUpdateGivenFunc?.Invoke((FVRFireArmAttachment)dataObject, data, ref modified);
            itemData.data = data;
            return modified;
        }
    }
}

namespace H3MP.Networking
{
    public enum ClientPackets { welcomeReceived = 1 }

    public sealed class Packet : IDisposable
    {
        public Packet(int id) { }
        public void Write(int value) { }
        public void Write(string value) { }
        public int UnreadLength() => 0;
        public int ReadInt() => 0;
        public string ReadString() => "";
        public void Dispose() { }
    }

    public static class ClientHandle
    {
        public static void Welcome(Packet packet) { }
    }

    public sealed class Client
    {
        public static Client singleton { get; } = new Client();
        public int ID;
    }

    public static class ClientSend
    {
        public static void SendTCPData(Packet packet) { }
        public static void WelcomeReceived() { }
    }
}

namespace H3MP
{
    public sealed class ConfigValues
    {
        public object this[string key] => "test";
    }

    public static class Mod
    {
        public static ConfigValues config { get; } = new ConfigValues();
    }

    public static class GameManager
    {
        public static string scene = "Sandbox";
        public static int instance;
        public static int colorIndex;
    }
}
