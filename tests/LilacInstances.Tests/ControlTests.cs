using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using LilacInstances.Core;
using LilacInstances.Windows;

namespace LilacInstances.Tests;

public sealed class ControlTests
{
    [Theory]
    [InlineData("click 10 20", "click|left|1|30|10|20")]
    [InlineData("CLICK 10 20 safe right double", "click|right|2|75|10|20")]
    [InlineData("dclick 1 2", "click|left|2|30|1|2")]
    [InlineData("move 0 0", "move|0|0")]
    [InlineData("drag 1 2 3 4", "drag|1|2|3|4|left|400")]
    [InlineData("rdrag 1 2 3 4 900", "drag|1|2|3|4|right|900")]
    [InlineData("scroll 5 6 -3", "scroll|5|6|-3|vertical")]
    [InlineData("hscroll 5 6 +3", "scroll|5|6|3|horizontal")]
    [InlineData("look -200 40", "look|-200|40|250")]
    [InlineData("park", "park|br")]
    [InlineData("park tl", "park|tl")]
    [InlineData("hold w,a 800 async", "hold|async|87,65|800")]
    [InlineData("walk w", "hold||87|500")]
    [InlineData("type  two  spaces; \"quotes\"\nand a line ", "type| two  spaces; \"quotes\"\nand a line ")]
    [InlineData("paste click 1 2", "paste|click 1 2")]
    [InlineData("run firefox", "run|firefox|")]
    [InlineData("""run "C:\My App\a.exe" -x "b c" """, """run|C:\My App\a.exe|-x "b c" """)]
    [InlineData("focus Mozilla Firefox", "focus|Mozilla Firefox")]
    [InlineData("settle", "settle|||||3000")]
    [InlineData("waitchange 500 region 1 2 30 40 must", "waitchange|1|2|30|40|must|500")]
    [InlineData("shot", "shot||||||shot")]
    [InlineData("shot menu region 1 2 30 40 grid", "shot|1|2|30|40|grid|menu")]
    [InlineData("burst 6 100 attack", "burst|6|100|attack")]
    public void Steps_are_checked_and_get_their_defaults(string step, string expected) =>
        Assert.Equal(expected.TrimEnd(), string.Join('|', Assert.Single(ControlScript.Parse([step], final: "none"))).TrimEnd(' '), ignoreCase: false, ignoreLineEndingDifferences: true);

    [Fact]
    public void Steps_with_several_parts_expand_in_order()
    {
        Assert.Equal(["key|17,65", "key|8"], ControlScript.Parse(["key ctrl+a backspace"], "none").Select(step => string.Join('|', step)));
        Assert.Equal(["move|5|6", "wait|300"], ControlScript.Parse(["hover 5 6"], "none").Select(step => string.Join('|', step)));
        Assert.Equal(["wait|1", "final|settle|grid"], ControlScript.Parse(["wait 1"], grid: true).Select(step => string.Join('|', step)));
    }

    [Theory]
    [InlineData("clik 1 2")]
    [InlineData("")]
    [InlineData("stop")]
    [InlineData("click 1")]
    [InlineData("click 1 2 3")]
    [InlineData("click -1 2")]
    [InlineData("click 1.5 2")]
    [InlineData("wait 50001")]
    [InlineData("wait")]
    [InlineData("type")]
    [InlineData("key hyper+x")]
    [InlineData("key")]
    [InlineData("shot region 1 2 3")]
    [InlineData("shot region 1 2 0 0")]
    [InlineData("run \"C:\\unclosed")]
    [InlineData("focus")]
    public void A_bad_step_is_reported_with_its_position_before_anything_runs(string step)
    {
        FormatException error = Assert.Throws<FormatException>(() => ControlScript.Parse(["wait 1", step]));
        Assert.StartsWith("Step 2", error.Message);
    }

    [Fact]
    public void Every_step_name_in_the_agent_reference_is_understood()
    {
        IEnumerable<string> names = ControlScript.Reference.Split('\n')
            .Where(line => line.StartsWith("  ", StringComparison.Ordinal))
            .SelectMany(line => line.Split("  ", StringSplitOptions.RemoveEmptyEntries)[0].Split(" | "))
            .Select(usage => usage.Trim().Split(' ')[0]);
        Assert.All(names, name =>
        {
            Exception? error = Record.Exception(() => ControlScript.Parse([name], "none"));
            Assert.DoesNotContain("Unknown step", error?.Message ?? string.Empty);
        });
    }

    [Theory]
    [InlineData("enter", new[] { 0x0D })]
    [InlineData("Ctrl+Shift+T", new[] { 0x11, 0x10, 0x54 })]
    [InlineData("alt+f4", new[] { 0x12, 0x73 })]
    [InlineData("f24", new[] { 0x87 })]
    [InlineData("ctrl+plus", new[] { 0x11, 0xBB })]
    public void Key_names_become_virtual_keys_in_press_order(string combination, int[] expected) =>
        Assert.Equal(expected, ControlKeys.Parse(combination));

    [Theory]
    [InlineData("f25")]
    [InlineData("ctrl+")]
    [InlineData("")]
    public void Unknown_keys_are_rejected(string combination) =>
        Assert.Throws<FormatException>(() => ControlKeys.Parse(combination));

    [Fact]
    public void Requests_and_responses_survive_the_pipe_format()
    {
        using MemoryStream stream = new();
        ControlProtocol.WriteRequest(stream, [["type", "héllo\n🦊"], ["windows"]]);
        ControlProtocol.WriteResponse(stream, new ControlResponse(false, "log", [new("final", [0x89, 2]), new("sheet", [0xFF])]));
        stream.Position = 0;

        IReadOnlyList<string[]> steps = ControlProtocol.ReadRequest(stream);
        Assert.Equal([["type", "héllo\n🦊"], ["windows"]], steps);
        ControlResponse response = ControlProtocol.ReadResponse(stream);
        Assert.False(response.Succeeded);
        Assert.Equal("log", response.Text);
        Assert.Equal(["final image/png", "sheet image/jpeg"], response.Images.Select(image => $"{image.Label} {image.MimeType}"));
        Assert.Equal([0x89, 2], response.Images[0].Data);
    }

    [Fact]
    public void Oversized_image_from_an_instance_is_refused()
    {
        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(true);
            writer.Write("log");
            writer.Write(1);
            writer.Write("final");
            writer.Write(int.MaxValue);
        }
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => ControlProtocol.ReadResponse(stream));
    }

    [Fact]
    public void Agent_control_is_off_unless_settings_say_otherwise()
    {
        InstanceUserSettings old = JsonSerializer.Deserialize<InstanceUserSettings>("""{"display_sizes":{}}""", AtomicJsonFile.Options)!;
        Assert.Empty(old.AgentControl);
        old.AgentControl.Add("instance-2");
        InstanceUserSettings saved = JsonSerializer.Deserialize<InstanceUserSettings>(JsonSerializer.Serialize(old, AtomicJsonFile.Options), AtomicJsonFile.Options)!;
        Assert.Equal(["instance-2"], saved.AgentControl);
    }

    [Fact]
    public void Helper_is_embedded_in_the_shared_library() =>
        Assert.Contains("LilacInstances.Control.exe", typeof(InstanceManagerClient).Assembly.GetManifestResourceNames());

    [Fact]
    public void Helper_folder_is_read_only_for_users_and_a_foreign_one_is_refused()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("lilac-control-");
        try
        {
            DirectoryInfo ours = new(Path.Combine(root.FullName, "ours"));
            InstanceControlLauncher.EnsureProtectedDirectory(ours);
            InstanceControlLauncher.EnsureProtectedDirectory(ours);
            SecurityIdentifier users = new(WellKnownSidType.BuiltinUsersSid, null);
            FileSystemAccessRule rule = Assert.Single(ours.GetAccessControl()
                .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), item => item.IdentityReference.Equals(users));
            Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, rule.FileSystemRights);

            DirectoryInfo unprotected = root.CreateSubdirectory("planted");
            Assert.Throws<UnauthorizedAccessException>(() => InstanceControlLauncher.EnsureProtectedDirectory(unprotected));
        }
        finally { root.Delete(recursive: true); }
    }
}
