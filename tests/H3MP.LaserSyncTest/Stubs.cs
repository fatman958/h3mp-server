using System;
using System.Collections.Generic;
using System.IO;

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
        public void LogError(string message) { }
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

    public sealed class CodeInstruction
    {
        public readonly System.Reflection.Emit.OpCode opcode;
        public readonly object operand;

        public CodeInstruction(System.Reflection.Emit.OpCode opcode, object operand)
        {
            this.opcode = opcode;
            this.operand = operand;
        }
    }

    public static class AccessTools
    {
        public static System.Reflection.MethodInfo Method(Type type, string name, Type[] parameters = null)
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static |
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            return parameters == null
                ? type.GetMethod(name, flags)
                : type.GetMethod(name, flags, null, parameters, null);
        }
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

namespace UnityEngine
{
    public struct Rect
    {
        public Rect(float x, float y, float width, float height) { }
    }

    public static class Screen
    {
        public static int width = 1920;
        public static int height = 1080;
    }

    public static class GUI
    {
        public delegate void WindowFunction(int id);
        public static Rect Window(int id, Rect rect, WindowFunction function, string title)
        {
            function(id);
            return rect;
        }
        public static void DragWindow() { }
    }

    public static class GUILayout
    {
        public static string ClickButtonText;
        public static readonly List<string> Labels = new List<string>();
        public static void BeginVertical() { }
        public static void EndVertical() { }
        public static void BeginHorizontal() { }
        public static void EndHorizontal() { }
        public static void Label(string text) => Labels.Add(text);
        public static void Space(float pixels) { }
        public static bool Button(string text) => ClickButtonText == text;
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
    public enum ClientPackets { welcomeReceived = 1, batchedPacket = 2 }
    public enum ServerPackets { welcome = 0 }

    public sealed class Packet : IDisposable
    {
        public Packet() { }
        public Packet(int id) { }
        public int readPos;
        public void Write(int value) { }
        public void Write(string value) { }
        public void Write(byte[] value) { }
        public void WriteLength() { }
        public int Length() => 0;
        public byte[] ToArray() => new byte[0];
        public int UnreadLength() => 0;
        public void Reset(bool resetData = false) { }
        public int ReadInt() => 0;
        public byte ReadByte() => 0;
        public bool ReadBool() => false;
        public float ReadFloat() => 0;
        public string ReadString() => "";
        public byte[] ReadBytes(int count, bool readLength = false) => new byte[count];
        public void Dispose() { }
    }

    public static class ClientHandle
    {
        public static void Welcome(Packet packet) { }
    }

    public sealed class Client
    {
        public static Client singleton { get; } = new Client();
        public static int dataBufferSize = 4096;
        public string IP = "localhost";
        public int ID;
        public UDP udp = new UDP();
        public TCP tcp = new TCP();
        public int DisconnectCount;
        public void Disconnect(bool sendToServer, int code) => DisconnectCount++;

        public sealed class TCP
        {
            public Stream stream = Stream.Null;
            public System.Net.Sockets.TcpClient socket;
            public byte[] receiveBuffer;
            public Packet receivedData;
            public void SendData(Packet packet, bool overrideWelcome = false) { }
            private int HandleData(byte[] data) => 0;
            public void ConnectCallback(IAsyncResult result) { }
        }

        public sealed class UDP
        {
            public System.Net.Sockets.UdpClient socket;
            public void SendData(Packet packet) { }
            public void HandleData(byte[] data) { }
        }
    }

    public static class ClientSend
    {
        public static Dictionary<object, byte[]> queuedPackets = new Dictionary<object, byte[]>();
        public static int SendTcpCallCount;
        public static void SendTCPData(Packet packet) => SendTcpCallCount++;
        public static void WelcomeReceived() { }
    }

    public static class ISClient
    {
        public static bool gotWelcome;
        public static int dataBufferSize = 4096;
        public static System.Net.Sockets.TcpClient socket;
        public static byte[] receiveBuffer;
        public static Packet receivedData;
        public static void Connect(string ip, ushort port) { }
        public static void SendData(Packet packet, bool overrideWelcome = false) { }
        public static void Disconnect(bool sendToServer, int code) { }
        private static int HandleData(byte[] data) => 0;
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
