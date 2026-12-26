using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime;

/// <summary>
/// Installs non-executable agent extension bundles and manages durable workflow definitions.
/// Plugins contribute manifests and skills without loading executable code into the runtime.
/// Definitions and run history are stored as runtime metadata in SQLite.
/// </summary>
public sealed class ExtensionManagementService
{
    private readonly AppConfig config;
    private readonly Persistence.SqliteSessionStore store;
    private readonly string _userSkillsRoot;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _pluginRoot;
    private const string PluginIndexKey = "agent_plugins_v1";
    private const string WorkflowIndexKey = "workflows_v1";
    private const string WorkflowRunsKey = "workflow_runs_v1";
    /// <summary>
    /// Creates the extension manager with data paths derived from runtime configuration.
    /// The optional skills root overrides the current user's default profile directory.
    /// </summary>
    public ExtensionManagementService(AppConfig config, Persistence.SqliteSessionStore store, string? userSkillsRoot = null)
    {
        this.config = config;
        this.store = store;
        _pluginRoot = Path.Combine(config.DataDir, "plugins");
        _userSkillsRoot = userSkillsRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
    /// <summary>
    /// Returns installed plugin manifests sorted by display name.
    /// </summary>
    public IReadOnlyList<AgentPluginManifestDto> ListPlugins()
        => ReadList<AgentPluginManifestDto>(PluginIndexKey).OrderBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase).ToList();
    /// <summary>
    /// Fetches and validates a plugin catalog over HTTPS with a 1 MB response limit.
    /// Redirects must remain on HTTPS, and malformed entries are skipped.
    /// </summary>
    public async Task<IReadOnlyList<AgentPluginCatalogEntryDto>> GetPluginCatalogAsync(string catalogUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(catalogUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Catalog URL must use HTTPS.");
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(20) };
        using HttpResponseMessage response = await client.GetAsync(uri, ct);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Catalog redirects must remain on HTTPS.");
        if (response.Content.Headers.ContentLength is > 1_048_576) throw new InvalidOperationException("Catalog response is larger than 1 MB.");
        await using Stream catalogStream = await response.Content.ReadAsStreamAsync(ct);
        using MemoryStream catalogBuffer = new();
        byte[] readBuffer = new byte[16 * 1024];
        int read;
        while ((read = await catalogStream.ReadAsync(readBuffer, ct)) > 0)
        {
            if (catalogBuffer.Length + read > 1_048_576) throw new InvalidOperationException("Catalog response is larger than 1 MB.");
            await catalogBuffer.WriteAsync(readBuffer.AsMemory(0, read), ct);
        }
        using JsonDocument doc = JsonDocument.Parse(catalogBuffer.ToArray());
        JsonElement entries = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement
            : doc.RootElement.TryGetProperty("plugins", out JsonElement plugins) ? plugins : default;
        if (entries.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Catalog must be a JSON array or contain a 'plugins' array.");
        List<AgentPluginCatalogEntryDto> result = [];
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string? id = OptionalManifestString(entry, "id");
            string? name = OptionalManifestString(entry, "name");
            string? source = OptionalManifestString(entry, "source");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(source)) continue;
            string version = OptionalManifestString(entry, "version") ?? "latest";
            string description = OptionalManifestString(entry, "description") ?? "";
            IReadOnlyList<string> providers = ReadStringArray(entry, "providers");
            result.Add(new AgentPluginCatalogEntryDto(id, name, version, description, source, providers));
        }
        return result;
    }
    /// <summary>
    /// Stages, validates, and atomically installs a local or HTTPS Git plugin package.
    /// Package manifests are checked for supported schema and provider values before activation.
    /// </summary>
    public async Task<AgentPluginManifestDto> InstallPluginAsync(InstallAgentPluginRequest request, CancellationToken ct = default)
    {
        string source = request.Source.Trim();
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException("Choose a local plugin folder or HTTPS Git URL.");
        Directory.CreateDirectory(_pluginRoot);
        string staging = Path.Combine(_pluginRoot, ".install-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (!Directory.Exists(source) && Uri.TryCreate(source, UriKind.Absolute, out Uri? uri))
            {
                if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrWhiteSpace(uri.UserInfo))
                    throw new InvalidOperationException("Plugin Git sources must use HTTPS and cannot embed credentials in the URL.");
                ProcessStartInfo psi = new("git") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
                psi.ArgumentList.Add("clone"); psi.ArgumentList.Add("--depth"); psi.ArgumentList.Add("1"); psi.ArgumentList.Add("--"); psi.ArgumentList.Add(source); psi.ArgumentList.Add(staging);
                using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start Git to install the plugin.");
                string stderr = await process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                if (process.ExitCode != 0) throw new InvalidOperationException($"Plugin clone failed: {stderr.Trim()}");
                string gitDir = Path.Combine(staging, ".git");
                if (Directory.Exists(gitDir)) Directory.Delete(gitDir, recursive: true);
            }
            else
            {
            string local = Path.GetFullPath(source);
                if (!Directory.Exists(local)) throw new DirectoryNotFoundException("Plugin folder was not found.");
                CopyDirectory(local, staging);
            }

            ValidatePackageSize(staging);
            string manifestPath = Path.Combine(staging, "pocketpilot.plugin.json");
            bool pocketPilotManifest = File.Exists(manifestPath);
            if (!pocketPilotManifest) manifestPath = Path.Combine(staging, ".claude-plugin", "plugin.json");
            if (!File.Exists(manifestPath)) throw new InvalidOperationException("Package needs pocketpilot.plugin.json or a Claude .claude-plugin/plugin.json manifest.");
            using JsonDocument manifestDoc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, ct));
            JsonElement root = manifestDoc.RootElement;
            string manifestName = RequiredManifestString(root, "name");
            string id = OptionalManifestString(root, "id") ?? Regex.Replace(manifestName.ToLowerInvariant(), "[^a-z0-9._-]+", "-").Trim('-');
            if (!Regex.IsMatch(id, "^[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}$")) throw new InvalidOperationException("Plugin id must contain only letters, numbers, dot, underscore, or dash.");
            string name = manifestName;
            string version = OptionalManifestString(root, "version") ?? "1.0.0";
            int manifestVersion = pocketPilotManifest && root.TryGetProperty("manifestVersion", out JsonElement mv) ? mv.GetInt32() : 1;
            if (manifestVersion != 1) throw new InvalidOperationException("Unsupported plugin manifest version.");
            IReadOnlyList<string> providers = pocketPilotManifest ? ReadStringArray(root, "providers").Select(value => value.ToLowerInvariant()).Distinct().ToList() : ["claude"];
            if (providers.Any(value => value is not ("claude" or "codex"))) throw new InvalidOperationException("Plugin providers currently support claude and codex.");
            if (providers.Count == 0) providers = ["claude", "codex"];
            IReadOnlyList<string> capabilities = pocketPilotManifest ? ReadStringArray(root, "capabilities") : [];
            string[] skills = FindSkillFiles(staging).Select(path => Path.GetRelativePath(staging, path).Replace('\\', '/')).ToArray();
            string destination = Path.Combine(_pluginRoot, id);
            List<AgentPluginManifestDto> all = ListPlugins().ToList();
            AgentPluginManifestDto? prior = all.FirstOrDefault(plugin => plugin.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (Directory.Exists(destination) && (prior is null || !request.UpdateExisting))
                throw new InvalidOperationException($"Plugin '{id}' is already installed. Use Update from its plugin card.");
            AgentPluginManifestDto installed = new(manifestVersion, id, name, version,
                OptionalManifestString(root, "description") ?? "", source, providers, skills, capabilities, false, DateTimeOffset.UtcNow);
            string? backup = null;
            if (Directory.Exists(destination))
            {
                backup = destination + ".backup-" + Guid.NewGuid().ToString("N");
                Directory.Move(destination, backup);
            }
            try { Directory.Move(staging, destination); }
            catch
            {
                if (backup is not null && Directory.Exists(backup)) Directory.Move(backup, destination);
                throw;
            }
            if (prior is not null && prior.Enabled) RemoveMaterializedPluginSkills(prior);
            if (backup is not null && Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
            all.RemoveAll(plugin => plugin.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            all.Add(installed);
            WriteList(PluginIndexKey, all);
            return installed;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }
    /// <summary>
    /// Enables a plugin by materializing its skills, or disables it by removing those materialized files.
    /// Persists the updated manifest after skill state changes.
    /// </summary>
    public AgentPluginManifestDto SetPluginEnabled(string id, bool enabled)
    {
        List<AgentPluginManifestDto> plugins = ListPlugins().ToList();
        int index = plugins.FindIndex(plugin => plugin.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new InvalidOperationException($"Plugin '{id}' is not installed.");
        if (enabled) MaterializePluginSkills(plugins[index]);
        else RemoveMaterializedPluginSkills(plugins[index]);
        plugins[index] = plugins[index] with { Enabled = enabled };
        WriteList(PluginIndexKey, plugins);
        return plugins[index];
    }
    /// <summary>
    /// Removes a plugin and its materialized skills from disk and the plugin index.
    /// Returns false when no installed plugin has the requested identifier.
    /// </summary>
    public bool UninstallPlugin(string id)
    {
        List<AgentPluginManifestDto> plugins = ListPlugins().ToList();
        AgentPluginManifestDto? plugin = plugins.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (plugin is null) return false;
        if (plugin.Enabled) RemoveMaterializedPluginSkills(plugin);
        string path = Path.GetFullPath(Path.Combine(_pluginRoot, plugin.Id));
        string root = Path.GetFullPath(_pluginRoot) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid plugin path.");
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        WriteList(PluginIndexKey, plugins.Where(item => item.Id != plugin.Id).ToList());
        return true;
    }
    /// <summary>
    /// Lists skills from installed plugins and configured user/workspace skill roots.
    /// An optional workspace path scopes workspace-provided skill discovery.
    /// </summary>
    public IReadOnlyList<AgentSkillDto> ListSkills(string? workspacePath = null)
    {
        List<AgentSkillDto> result = [];
        foreach (AgentPluginManifestDto plugin in ListPlugins())
        {
            string pluginDir = Path.Combine(_pluginRoot, plugin.Id);
            foreach (string relative in plugin.Skills)
                AddSkillFile(result, Path.Combine(pluginDir, relative), "plugin", plugin.Providers, plugin.Id);
        }
        string profile = _userSkillsRoot;
        AddSkillDirectory(result, Path.Combine(profile, ".agents", "skills"), "user", ["codex"]);
        AddSkillDirectory(result, Path.Combine(profile, ".claude", "skills"), "user", ["claude"]);
        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            string workspace = config.ResolveProjectPath(workspacePath);
            AddSkillDirectory(result, Path.Combine(workspace, ".agents", "skills"), "workspace", ["codex"]);
            AddSkillDirectory(result, Path.Combine(workspace, ".claude", "skills"), "workspace", ["claude"]);
        }
        return result.GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
    /// <summary>
    /// Validates and writes a skill to its requested user or workspace scope.
    /// Returns the skill records available after the write.
    /// </summary>
    public IReadOnlyList<AgentSkillDto> SaveSkill(SaveAgentSkillRequest request)
    {
        string slug = Regex.Replace(request.Name.Trim().ToLowerInvariant(), "[^a-z0-9-]+", "-").Trim('-');
        if (slug.Length is < 1 or > 80) throw new InvalidOperationException("Skill name must contain 1 to 80 letters, numbers, or dashes.");
        if (request.Provider is not ("claude" or "codex" or "both")) throw new InvalidOperationException("Choose Claude Code, Codex, or both.");
        if (request.Scope is not ("user" or "workspace")) throw new InvalidOperationException("Choose user or workspace skill scope.");
        if (string.IsNullOrWhiteSpace(request.Content)) throw new InvalidOperationException("Skill instructions are required.");
        if (request.Content.Length > 2 * 1024 * 1024) throw new InvalidOperationException("Skill instructions cannot exceed 2 MB.");
        string[] providers = request.Provider == "both" ? ["claude", "codex"] : [request.Provider];
        string profile = _userSkillsRoot;
        List<(string Path, string Provider)> targets = [];
        foreach (string provider in providers)
        {
            string root;
            if (request.Scope == "user") root = Path.Combine(profile, provider == "codex" ? ".agents" : ".claude", "skills");
            else
            {
                if (string.IsNullOrWhiteSpace(request.WorkspacePath)) throw new InvalidOperationException("Choose a workspace for workspace-scoped skills.");
                root = Path.Combine(config.ResolveProjectPath(request.WorkspacePath), provider == "codex" ? ".agents" : ".claude", "skills");
            }
            string path = Path.Combine(root, slug, "SKILL.md");
            if (File.Exists(path) && !request.Overwrite) throw new InvalidOperationException($"A skill named '{slug}' already exists for {provider}. Choose another name or edit the existing skill.");
            targets.Add((path, provider));
        }
        List<AgentSkillDto> saved = [];
        string safeDescription = request.Description.Replace('\r', ' ').Replace('\n', ' ').Trim().Replace("\"", "\\\"");
        foreach ((string path, string provider) in targets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string normalized = NormalizeSkillContent(request.Content.Trim(), slug, safeDescription, request.Name.Trim());
            File.WriteAllText(path, normalized, new System.Text.UTF8Encoding(false));
            saved.Add(new AgentSkillDto(slug, safeDescription, normalized, path, request.Scope, [provider]));
        }
        return saved;
    }
    /// <summary>
    /// Lists workflow definitions, optionally including global and matching workspace workflows.
    /// </summary>
    public IReadOnlyList<WorkflowDefinitionDto> ListWorkflows(string? workspacePath = null)
        => ReadList<WorkflowDefinitionDto>(WorkflowIndexKey)
            .Where(workflow => string.IsNullOrWhiteSpace(workspacePath) || string.IsNullOrWhiteSpace(workflow.WorkspacePath) || PathEquals(workflow.WorkspacePath, workspacePath))
            .OrderBy(workflow => workflow.Name, StringComparer.OrdinalIgnoreCase).ToList();
    /// <summary>
    /// Validates and saves a durable workflow definition with a new version number.
    /// Workflow steps are limited to agent and approval kinds with bounded prompt sizes.
    /// Workspace-bound workflows are resolved through configured workspace policy.
    /// </summary>
    public WorkflowDefinitionDto SaveWorkflow(SaveWorkflowRequest request)
    {
        string name = request.Name.Trim();
        if (name.Length is < 1 or > 120) throw new InvalidOperationException("Workflow name must be between 1 and 120 characters.");
        if (request.Steps.Count == 0) throw new InvalidOperationException("Add at least one workflow step.");
        if (request.Steps.Count > 30) throw new InvalidOperationException("A workflow can contain up to 30 steps.");
        if (request.Steps.Any(step => step.Prompt?.Length > 100_000)) throw new InvalidOperationException("Workflow step prompts cannot exceed 100 KB.");
        foreach (WorkflowStepDto step in request.Steps)
        {
            if (step.Kind is not ("agent" or "approval")) throw new InvalidOperationException($"Unsupported workflow step kind '{step.Kind}'.");
            if (step.Kind == "agent" && string.IsNullOrWhiteSpace(step.Prompt)) throw new InvalidOperationException($"Agent step '{step.Name}' needs a prompt.");
        }
        string? workspace = string.IsNullOrWhiteSpace(request.WorkspacePath) ? null : config.ResolveProjectPath(request.WorkspacePath);
        List<WorkflowDefinitionDto> all = ReadList<WorkflowDefinitionDto>(WorkflowIndexKey);
        WorkflowDefinitionDto? prior = all.FirstOrDefault(item => item.Id == request.Id);
        WorkflowDefinitionDto workflow = new(prior?.Id ?? Guid.NewGuid().ToString("N"), name, request.Description.Trim(), (prior?.Version ?? 0) + 1, workspace, request.Steps, request.Enabled, DateTimeOffset.UtcNow);
        all.RemoveAll(item => item.Id == workflow.Id); all.Add(workflow); WriteList(WorkflowIndexKey, all);
        return workflow;
    }
    /// <summary>
    /// Deletes a workflow definition by identifier.
    /// Returns false when no definition was removed.
    /// </summary>
    public bool DeleteWorkflow(string id)
    {
        List<WorkflowDefinitionDto> all = ReadList<WorkflowDefinitionDto>(WorkflowIndexKey);
        int removed = all.RemoveAll(item => item.Id == id);
        if (removed > 0) WriteList(WorkflowIndexKey, all);
        return removed > 0;
    }
    /// <summary>
    /// Lists workflow runs newest-first, optionally filtered by workflow identifier.
    /// </summary>
    public IReadOnlyList<WorkflowRunDto> ListWorkflowRuns(string? workflowId = null)
        => ReadList<WorkflowRunDto>(WorkflowRunsKey).Where(run => string.IsNullOrWhiteSpace(workflowId) || run.WorkflowId == workflowId).OrderByDescending(run => run.StartedAt).ToList();
    /// <summary>
    /// Stores or replaces a workflow run record using its run identifier.
    /// </summary>
    public void SaveWorkflowRun(WorkflowRunDto run)
    {
        List<WorkflowRunDto> all = ReadList<WorkflowRunDto>(WorkflowRunsKey);
        all.RemoveAll(item => item.Id == run.Id); all.Add(run);
        WriteList(WorkflowRunsKey, all);
    }

    private List<T> ReadList<T>(string key)
    {
        string? json = store.GetMetadata(key);
        return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? [];
    }
    private void WriteList<T>(string key, List<T> values) => store.SetMetadata(key, JsonSerializer.Serialize(values));
    private static bool PathEquals(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string RequiredManifestString(JsonElement element, string key) => OptionalManifestString(element, key) is { Length: > 0 } value ? value : throw new InvalidOperationException($"Plugin manifest requires '{key}'.");
    private static string? OptionalManifestString(JsonElement element, string key) => element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string key) => element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList() : [];
    private static string[] FindSkillFiles(string root) => Directory.Exists(Path.Combine(root, "skills")) ? Directory.GetFiles(Path.Combine(root, "skills"), "SKILL.md", SearchOption.AllDirectories) : [];
    private static void AddSkillDirectory(List<AgentSkillDto> result, string root, string scope, IReadOnlyList<string> providers)
    {
        if (Directory.Exists(root))
        {
            foreach (string path in Directory.GetFiles(root, "SKILL.md", SearchOption.AllDirectories))
            {
                string marker = Path.Combine(Path.GetDirectoryName(path)!, ".pocketpilot-plugin");
                if (File.Exists(marker)) continue;
                AddSkillFile(result, path, scope, providers, null);
            }
        }
    }
    private static void AddSkillFile(List<AgentSkillDto> result, string path, string scope, IReadOnlyList<string> providers, string? pluginId)
    {
        if (!File.Exists(path)) return;
        if (new FileInfo(path).Length > 2 * 1024 * 1024) return;
        string text = File.ReadAllText(path);
        string folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? Path.GetFileNameWithoutExtension(path);
        string[] lines = text.Split('\n').Select(line => line.Trim()).ToArray();
        string? frontmatterDescription = lines.Length > 0 && lines[0] == "---"
            ? lines.Skip(1).TakeWhile(line => line != "---").FirstOrDefault(line => line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))?[12..].Trim().Trim('"', '\'')
            : null;
        string description = frontmatterDescription is { Length: > 0 }
            ? frontmatterDescription
            : lines.FirstOrDefault(line => line.Length > 0 && !line.StartsWith('#') && line != "---") ?? "Agent skill";
        result.Add(new AgentSkillDto(folder, description, text, path, scope, providers, pluginId));
    }

    private void MaterializePluginSkills(AgentPluginManifestDto plugin)
    {
        string pluginDir = Path.GetFullPath(Path.Combine(_pluginRoot, plugin.Id));
        string profile = _userSkillsRoot;
        List<(string Source, string Destination, string Marker)> installs = [];
        foreach (string relative in plugin.Skills)
        {
            string source = Path.GetFullPath(Path.Combine(pluginDir, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!source.StartsWith(pluginDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Plugin contains an invalid skill path.");
            string skillName = Path.GetFileName(Path.GetDirectoryName(source)) ?? plugin.Id;
            foreach (string provider in plugin.Providers)
            {
                string root = Path.Combine(profile, provider == "codex" ? ".agents" : ".claude", "skills");
                string destination = Path.Combine(root, skillName);
                string marker = Path.Combine(destination, ".pocketpilot-plugin");
                if (Directory.Exists(destination))
                {
                    string[] owner = File.Exists(marker) ? File.ReadAllText(marker).Split('\n', 2) : [];
                    if (owner.Length != 2 || owner[0].Trim() != plugin.Id || owner[1].Trim() != SkillSnapshot(destination))
                        throw new InvalidOperationException($"Skill '{skillName}' already exists or was edited in {provider}'s user skill folder. Move or rename it before enabling this plugin.");
                }
                installs.Add((Path.GetDirectoryName(source)!, destination, marker));
            }
        }
        foreach ((string source, string destination, string _) in installs)
        {
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
            CopyDirectory(source, destination);
        }
        foreach ((string _, string destination, string _) in installs)
            File.WriteAllText(Path.Combine(destination, ".pocketpilot-plugin"), $"{plugin.Id}\n{SkillSnapshot(destination)}");
    }

    private void RemoveMaterializedPluginSkills(AgentPluginManifestDto plugin)
    {
        string profile = _userSkillsRoot;
        foreach (string relative in plugin.Skills)
        {
            string skillName = Path.GetFileName(Path.GetDirectoryName(relative.Replace('/', Path.DirectorySeparatorChar))) ?? plugin.Id;
            foreach (string provider in plugin.Providers)
            {
                string destination = Path.Combine(profile, provider == "codex" ? ".agents" : ".claude", "skills", skillName);
                string marker = Path.Combine(destination, ".pocketpilot-plugin");
                if (!File.Exists(marker)) continue;
                string[] owner = File.ReadAllText(marker).Split('\n', 2);
                if (owner.Length == 2 && owner[0].Trim() == plugin.Id && owner[1].Trim() == SkillSnapshot(destination))
                    Directory.Delete(destination, recursive: true);
                else File.Delete(marker);
            }
        }
    }
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (string dir in Directory.GetDirectories(source).Where(path => !Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase))) CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    private static string SkillSnapshot(string directory)
    {
        string payload = string.Join('\n', Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).Equals(".pocketpilot-plugin", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/') + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static string NormalizeSkillContent(string content, string slug, string description, string displayName)
    {
        string body;
        List<string> metadata = [];
        if (content.StartsWith("---", StringComparison.Ordinal))
        {
            int closing = content.IndexOf("\n---", 3, StringComparison.Ordinal);
            if (closing >= 0)
            {
                metadata = content[3..closing].Split('\n').Select(line => line.TrimEnd('\r')).ToList();
                body = content[(closing + 4)..].TrimStart('\r', '\n');
            }
            else body = content;
        }
        else body = content;

        bool hasName = false, hasDescription = false;
        for (int i = 0; i < metadata.Count; i++)
        {
            if (metadata[i].StartsWith("name:", StringComparison.OrdinalIgnoreCase)) { metadata[i] = $"name: {slug}"; hasName = true; }
            else if (metadata[i].StartsWith("description:", StringComparison.OrdinalIgnoreCase)) { metadata[i] = $"description: \"{description}\""; hasDescription = true; }
        }
        if (!hasName) metadata.Insert(0, $"name: {slug}");
        if (!hasDescription) metadata.Add($"description: \"{description}\"");
        string trimmedBody = body.Trim();
        string heading = $"# {displayName}";
        string instructions = trimmedBody.StartsWith(heading, StringComparison.OrdinalIgnoreCase) ? trimmedBody : $"{heading}\n\n{trimmedBody}";
        return $"---\n{string.Join('\n', metadata)}\n---\n\n{instructions}\n";
    }

    private static void ValidatePackageSize(string root)
    {
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        if (files.Length > 2000) throw new InvalidOperationException("Plugin packages may contain at most 2,000 files.");
        long total = 0;
        foreach (string file in files)
        {
            total += new FileInfo(file).Length;
            if (total > 50L * 1024 * 1024) throw new InvalidOperationException("Plugin packages may not exceed 50 MB.");
        }
    }
}
