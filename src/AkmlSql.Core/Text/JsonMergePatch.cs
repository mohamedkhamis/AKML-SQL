using System.Linq;
using System.Text.Json.Nodes;

namespace AkmlSql.Core.Text
{
    /// <summary>
    /// JSON merge patches (RFC 7386) between two objects: a value sets, <c>null</c> removes, an object goes into the object of
    /// that name. The browser makes one from the settings a person changed, the engine applies it to the account's settings
    /// document (UI test 2026-12-29, ST-1). A value that is itself null cannot be carried: the format has no way to say it.
    /// </summary>
    public static class JsonMergePatch
    {
        /// <summary>Applies <paramref name="patch"/> to <paramref name="target"/>, which is changed and returned.</summary>
        public static JsonObject Apply(JsonObject target, JsonObject patch)
        {
            foreach (var change in patch)
            {
                if (change.Value == null) target.Remove(change.Key);
                else if (change.Value is JsonObject inner)
                    target[change.Key] = target[change.Key] is JsonObject existing ? Apply(existing, inner) : Apply(new JsonObject(), inner);
                else target[change.Key] = change.Value.DeepClone();
            }
            return target;
        }

        /// <summary>The patch that turns <paramref name="from"/> into <paramref name="to"/>; empty when they say the same.</summary>
        public static JsonObject Diff(JsonObject from, JsonObject to)
        {
            var patch = new JsonObject();
            foreach (var now in to)
            {
                if (!from.TryGetPropertyValue(now.Key, out var before)) patch[now.Key] = now.Value?.DeepClone();
                else if (before is JsonObject was && now.Value is JsonObject inner)
                {
                    var changed = Diff(was, inner);
                    if (changed.Count > 0) patch[now.Key] = changed;
                }
                else if (!JsonNode.DeepEquals(before, now.Value)) patch[now.Key] = now.Value?.DeepClone();
            }
            foreach (var gone in from.Where(p => !to.ContainsKey(p.Key))) patch[gone.Key] = null;
            return patch;
        }

        /// <summary>One patch that does what <paramref name="first"/> and then <paramref name="then"/> do; <paramref name="first"/> is changed and returned.</summary>
        public static JsonObject Combine(JsonObject first, JsonObject then)
        {
            foreach (var change in then)
            {
                if (change.Value is JsonObject inner && first[change.Key] is JsonObject existing) Combine(existing, inner);
                else first[change.Key] = change.Value?.DeepClone();
            }
            return first;
        }
    }
}
