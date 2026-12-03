using System.Reflection;
using System.Runtime.Loader;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace UmbrellaRanked.Integrations;

// The only place that talks to cs2-tags. cs2-tags is GPL-3.0 and this plugin is MIT, so
// there is no compile-time reference to TagsApi.dll: everything goes through reflection,
// and the dll is looked up by name in the default load context (CounterStrikeSharp serves
// it from its shared folder). Game thread only.
internal sealed class Cs2TagsBridge
{
    private const string AssemblyNameText = "TagsApi";

    private readonly ILogger _logger;
    private readonly object _capability;
    private readonly MethodInfo _capabilityGet;
    private readonly EventInfo _onTagsUpdatedPost;
    private readonly MethodInfo _setAttribute;
    private readonly MethodInfo _resetAttribute;
    private readonly MethodInfo _getAttribute;
    private readonly MethodInfo _getChatSound;
    private readonly MethodInfo _setChatSound;
    private readonly PropertyInfo _roleProperty;
    private readonly Type _updatedHandlerType;
    private readonly object _scoreTagValue;
    private readonly object _chatTagValue;
    private readonly object _bothTagValue;

    private object? _instance;
    private Delegate? _handler;
    private bool _faulted;
    private bool _warnedCall;
    private int _probeSlot = -1;
    private bool _probeHit;
    private string? _probeRole;

    private Cs2TagsBridge(
        ILogger logger,
        object capability,
        MethodInfo capabilityGet,
        EventInfo onTagsUpdatedPost,
        MethodInfo setAttribute,
        MethodInfo resetAttribute,
        MethodInfo getAttribute,
        MethodInfo getChatSound,
        MethodInfo setChatSound,
        PropertyInfo roleProperty,
        Type tagTypeEnum,
        Type updatedHandlerType)
    {
        _logger = logger;
        _capability = capability;
        _capabilityGet = capabilityGet;
        _onTagsUpdatedPost = onTagsUpdatedPost;
        _setAttribute = setAttribute;
        _resetAttribute = resetAttribute;
        _getAttribute = getAttribute;
        _getChatSound = getChatSound;
        _setChatSound = setChatSound;
        _roleProperty = roleProperty;
        _updatedHandlerType = updatedHandlerType;
        _scoreTagValue = Enum.Parse(tagTypeEnum, "ScoreTag");
        _chatTagValue = Enum.Parse(tagTypeEnum, "ChatTag");
        _bothTagValue = Enum.ToObject(
            tagTypeEnum,
            Convert.ToInt64(_scoreTagValue) | Convert.ToInt64(_chatTagValue));
    }

    // Calls into cs2-tags that threw since the bridge was created. The service compares it
    // before and after the calls for one player to know that player was skipped.
    public int FailureCount { get; private set; }

    public bool HasInstance => _instance != null;

    // Returns null when the integration cannot work in this process. reason is "missing"
    // (TagsApi.dll not there), "too old" (an old cs2-tags without the 1.2.1 API that Umbrella Tags ships) or
    // "unusable" (the API is there but some member we need is not).
    public static Cs2TagsBridge? TryCreate(ILogger logger, out string reason)
    {
        Assembly assembly;
        try
        {
            assembly = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(AssemblyNameText));
        }
        catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            logger.LogDebug(exception, "TagsApi could not be loaded.");
            reason = "missing";
            return null;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "TagsApi could not be loaded because of an unexpected error.");
            reason = "unusable";
            return null;
        }

        try
        {
            var apiType = assembly.GetType("TagsApi.ITagApi");
            var tagClass = assembly.GetType("TagsApi.Tags+Tag");
            var tagTypeEnum = assembly.GetType("TagsApi.Tags+TagType");
            var hostType = assembly.GetType("TagsApi.TagsApiHost");
            if (apiType == null || tagClass == null || tagTypeEnum == null)
            {
                reason = "unusable";
                return null;
            }

            // Markers of the 1.2.1 API: the per player reload and the host type exist only there.
            var player = typeof(CCSPlayerController);
            if (apiType.GetMethod("ReloadTags", [player]) == null || hostType == null)
            {
                reason = "too old";
                return null;
            }

            var roleProperty = tagClass.GetProperty("Role");
            var cloneMethod = tagClass.GetMethod("Clone", Type.EmptyTypes);
            if (roleProperty == null || cloneMethod == null || !roleProperty.CanRead || !roleProperty.CanWrite)
            {
                reason = "too old";
                return null;
            }

            // Behaviour check: in 1.2.1 a cloned tag keeps its Role, which is how a
            // [Default] tag (no Role) is told apart from a tag of the player's own.
            var sample = Activator.CreateInstance(tagClass)!;
            roleProperty.SetValue(sample, "#probe");
            var clone = cloneMethod.Invoke(sample, null);
            if (clone == null || !string.Equals(roleProperty.GetValue(clone) as string, "#probe", StringComparison.Ordinal))
            {
                reason = "too old";
                return null;
            }

            var capabilityField = apiType.GetField("Capability", BindingFlags.Public | BindingFlags.Static);
            var capability = capabilityField?.GetValue(null);
            var capabilityGet = capability?.GetType().GetMethod("Get", Type.EmptyTypes);
            var onPost = apiType.GetEvent("OnTagsUpdatedPost");
            var setAttribute = apiType.GetMethod("SetAttribute", [player, tagTypeEnum, typeof(string)]);
            var resetAttribute = apiType.GetMethod("ResetAttribute", [player, tagTypeEnum]);
            var getAttribute = apiType.GetMethod("GetAttribute", [player, tagTypeEnum]);
            var getChatSound = apiType.GetMethod("GetPlayerChatSound", [player]);
            var setChatSound = apiType.GetMethod("SetPlayerChatSound", [player, typeof(bool)]);
            var handlerType = onPost?.EventHandlerType;

            if (capability == null || capabilityGet == null || onPost == null || setAttribute == null
                || resetAttribute == null || getAttribute == null || getChatSound == null || setChatSound == null
                || handlerType == null || !Enum.IsDefined(tagTypeEnum, "ScoreTag") || !Enum.IsDefined(tagTypeEnum, "ChatTag"))
            {
                reason = "unusable";
                return null;
            }

            reason = string.Empty;
            return new Cs2TagsBridge(
                logger, capability, capabilityGet, onPost, setAttribute, resetAttribute, getAttribute,
                getChatSound, setChatSound, roleProperty, tagTypeEnum, handlerType);
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "TagsApi could not be inspected.");
            reason = "unusable";
            return null;
        }
    }

    // Asks CounterStrikeSharp for the live API instance. Called on every pass because the
    // instance changes when cs2-tags is reloaded. rebound is true when the instance is not
    // the one seen last time (replaced, gone, or seen for the first time): the caller must
    // forget what it applied, because cs2-tags drops every override when it unloads.
    public bool TryAcquire(out bool rebound)
    {
        rebound = false;
        object? current;

        try
        {
            current = _capabilityGet.Invoke(_capability, null);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is KeyNotFoundException)
        {
            current = null;
        }
        catch (Exception exception)
        {
            CallFailed(exception);
            current = null;
        }

        if (!ReferenceEquals(current, _instance))
        {
            rebound = true;
            Unsubscribe();
            _instance = current;
            _faulted = false;
            _warnedCall = false;

            if (current != null)
            {
                Subscribe(current);
            }
        }

        return _instance != null && !_faulted;
    }

    // Side effect free look at whether cs2-tags is loaded right now. Used by the status
    // line so it does not wait for the next pass to notice an unload.
    public bool PeekAvailable()
    {
        try
        {
            return _capabilityGet.Invoke(_capability, null) != null;
        }
        catch
        {
            return false;
        }
    }

    // Only meaningful right after a successful TryAcquire. Fires cs2-tags' own
    // OnTagsUpdatedPost with the cached tag of the player by writing the chat sound it
    // already has, and reads the Role from that event. Role null or blank is the [Default]
    // tag. Returns false when the event did not come back (the player has no tag identity
    // yet): the caller must then not decide anything.
    public bool TryProbeRole(CCSPlayerController player, out string? role)
    {
        role = null;
        var instance = _instance;
        if (instance == null || _faulted)
        {
            return false;
        }

        _probeSlot = player.Slot;
        _probeHit = false;
        _probeRole = null;

        try
        {
            var sound = _getChatSound.Invoke(instance, [player]);
            _setChatSound.Invoke(instance, [player, sound]);
        }
        catch (Exception exception)
        {
            CallFailed(exception);
            return false;
        }
        finally
        {
            _probeSlot = -1;
        }

        if (!_probeHit)
        {
            return false;
        }

        role = _probeRole;
        return true;
    }

    // force: used when taking tags back on unload, which is tried even after the bridge
    // gave up on a broken cs2-tags.
    public string? GetAttribute(CCSPlayerController player, bool chat, bool force = false)
    {
        var instance = _instance;
        if (instance == null || (_faulted && !force))
        {
            return null;
        }

        try
        {
            return _getAttribute.Invoke(instance, [player, chat ? _chatTagValue : _scoreTagValue]) as string;
        }
        catch (Exception exception)
        {
            CallFailed(exception);
            return null;
        }
    }

    public void Set(CCSPlayerController player, bool chat, string value)
    {
        var instance = _instance;
        if (instance == null || _faulted)
        {
            return;
        }

        try
        {
            _setAttribute.Invoke(instance, [player, chat ? _chatTagValue : _scoreTagValue, value]);
        }
        catch (Exception exception)
        {
            CallFailed(exception);
        }
    }

    // Puts the player's own tag values back (cs2-tags reads them from its config).
    public void Reset(CCSPlayerController player, bool score, bool chat, bool force = false)
    {
        var instance = _instance;
        if ((!score && !chat) || instance == null || (_faulted && !force))
        {
            return;
        }

        var types = score && chat ? _bothTagValue : score ? _scoreTagValue : _chatTagValue;

        try
        {
            _resetAttribute.Invoke(instance, [player, types]);
        }
        catch (Exception exception)
        {
            CallFailed(exception);
        }
    }

    public void Detach()
    {
        Unsubscribe();
        _instance = null;
    }

    // Called by cs2-tags from inside its own event dispatch on the game thread. It must
    // never call the API (cs2-tags suppresses nested events) and a failure here must not
    // reach cs2-tags.
    private void OnTagsUpdatedPost(CCSPlayerController? player, object? tag)
    {
        try
        {
            if (player == null || tag == null || _probeSlot < 0 || player.Slot != _probeSlot)
            {
                return;
            }

            _probeRole = _roleProperty.GetValue(tag) as string;
            _probeHit = true;
        }
        catch
        {
            // Leaving _probeHit false makes the probe fail safe.
        }
    }

    private void Subscribe(object instance)
    {
        try
        {
            var method = typeof(Cs2TagsBridge).GetMethod(nameof(OnTagsUpdatedPost), BindingFlags.Instance | BindingFlags.NonPublic)!;
            _handler = Delegate.CreateDelegate(_updatedHandlerType, this, method);
            _onTagsUpdatedPost.AddEventHandler(instance, _handler);
        }
        catch (Exception exception)
        {
            _handler = null;
            MarkFaulted(exception);
        }
    }

    private void Unsubscribe()
    {
        var instance = _instance;
        var handler = _handler;
        _handler = null;
        if (instance == null || handler == null)
        {
            return;
        }

        try
        {
            _onTagsUpdatedPost.RemoveEventHandler(instance, handler);
        }
        catch
        {
            // The old instance may already be torn down.
        }
    }

    // One call failed. The service skips that player for the pass and only gives up on the
    // whole instance (MarkFaulted) after several passes in which every player failed.
    private void CallFailed(Exception exception)
    {
        if (exception is TargetInvocationException { InnerException: { } inner })
        {
            exception = inner;
        }

        FailureCount++;
        if (!_warnedCall)
        {
            _warnedCall = true;
            _logger.LogWarning(exception, "A call to the cs2-tags API failed. That player is skipped for this pass.");
        }
        else
        {
            _logger.LogDebug(exception, "A call to the cs2-tags API failed.");
        }
    }

    public void MarkFaulted(Exception? exception = null)
    {
        if (exception is TargetInvocationException { InnerException: { } inner })
        {
            exception = inner;
        }

        if (!_faulted)
        {
            _faulted = true;
            _logger.LogWarning(exception, "cs2-tags integration stopped until cs2-tags is reloaded: the cs2-tags API keeps failing.");
        }
    }
}
