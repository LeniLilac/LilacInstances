using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LilacInstances.Core;

/// <summary>A picture taken inside an instance: PNG, or JPEG when that would be large.</summary>
public sealed class ControlImage(string label, byte[] data)
{
    public string Label { get; } = label;
    public byte[] Data { get; } = data;
    public string MimeType => Data.Length > 0 && Data[0] == 0x89 ? "image/png" : "image/jpeg";
}

/// <summary><see cref="Text"/> is what happened, step by step; it ends with the reason when <see cref="Succeeded"/> is false.</summary>
public sealed class ControlResponse(bool succeeded, string text, IReadOnlyList<ControlImage> images)
{
    public bool Succeeded { get; } = succeeded;
    public string Text { get; } = text;
    public IReadOnlyList<ControlImage> Images { get; } = images;
}

/// <summary>
/// Wire format between the owner's process and LilacInstances.Control.exe inside an instance. Each pipe connection
/// carries one request (steps from ControlScript, each a name and its arguments) and one response.
/// Compiled into both sides (net10.0 and net48), so keep it to shared APIs.
/// </summary>
public static class ControlProtocol
{
    /// <summary>The only step ControlScript never produces: tells the helper to let go of everything and exit.</summary>
    public const string StopStep = "stop";

    private const int MaxItems = 256;
    private const int MaxImageBytes = 32 * 1024 * 1024;

    /// <summary>Bump the version when the format changes, so a new app never talks to an old helper.</summary>
    public static string PipeName(string instanceId) => "LilacInstances.Control.v1." + instanceId;

    public static void WriteRequest(Stream stream, IReadOnlyList<string[]> steps) => Send(stream, writer =>
    {
        writer.Write(steps.Count);
        foreach (string[] step in steps)
        {
            writer.Write(step.Length);
            foreach (string part in step) writer.Write(part);
        }
    });

    public static IReadOnlyList<string[]> ReadRequest(Stream stream)
    {
        using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        string[][] steps = new string[ReadCount(reader, MaxItems)][];
        for (int index = 0; index < steps.Length; index++)
        {
            steps[index] = new string[ReadCount(reader, MaxItems)];
            for (int part = 0; part < steps[index].Length; part++) steps[index][part] = reader.ReadString();
        }
        return steps;
    }

    public static void WriteResponse(Stream stream, ControlResponse response) => Send(stream, writer =>
    {
        writer.Write(response.Succeeded);
        writer.Write(response.Text);
        writer.Write(response.Images.Count);
        foreach (ControlImage image in response.Images)
        {
            writer.Write(image.Label);
            writer.Write(image.Data.Length);
            writer.Write(image.Data);
        }
    });

    public static ControlResponse ReadResponse(Stream stream)
    {
        using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        bool succeeded = reader.ReadBoolean();
        string text = reader.ReadString();
        ControlImage[] images = new ControlImage[ReadCount(reader, MaxItems)];
        for (int index = 0; index < images.Length; index++)
        {
            string label = reader.ReadString();
            int length = ReadCount(reader, MaxImageBytes);
            byte[] data = reader.ReadBytes(length);
            if (data.Length != length) throw new EndOfStreamException("The control message was cut short.");
            images[index] = new ControlImage(label, data);
        }
        return new ControlResponse(succeeded, text, images);
    }

    private static int ReadCount(BinaryReader reader, int limit)
    {
        int count = reader.ReadInt32();
        return count >= 0 && count <= limit ? count : throw new InvalidDataException("The control message is malformed.");
    }

    private static void Send(Stream stream, Action<BinaryWriter> write)
    {
        using MemoryStream buffer = new();
        using (BinaryWriter writer = new(buffer, Encoding.UTF8, leaveOpen: true)) write(writer);
        buffer.Position = 0;
        buffer.CopyTo(stream);
        stream.Flush();
    }
}
