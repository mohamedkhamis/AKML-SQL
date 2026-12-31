using System.Text.Json.Nodes;
using AkmlSql.Core.Text;
using Xunit;

namespace AkmlSql.Core.Tests.Text
{
    /// <summary>UI test 2026-12-29, ST-1: the patch a browser saves its changed settings with.</summary>
    public class JsonMergePatchTests
    {
        private static JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;

        private static void Same(string expected, JsonObject actual) =>
            Assert.True(JsonNode.DeepEquals(Parse(expected), actual), $"expected {expected}, got {actual.ToJsonString()}");

        // The object cases of RFC 7386, appendix A.
        [Theory]
        [InlineData("""{"a":"b"}""", """{"a":"c"}""", """{"a":"c"}""")]
        [InlineData("""{"a":"b"}""", """{"b":"c"}""", """{"a":"b","b":"c"}""")]
        [InlineData("""{"a":"b"}""", """{"a":null}""", """{}""")]
        [InlineData("""{"a":"b","b":"c"}""", """{"a":null}""", """{"b":"c"}""")]
        [InlineData("""{"a":["b"]}""", """{"a":"c"}""", """{"a":"c"}""")]
        [InlineData("""{"a":"c"}""", """{"a":["b"]}""", """{"a":["b"]}""")]
        [InlineData("""{"a":{"b":"c"}}""", """{"a":{"b":"d","c":null}}""", """{"a":{"b":"d"}}""")]
        [InlineData("""{"a":[{"b":"c"}]}""", """{"a":[1]}""", """{"a":[1]}""")]
        [InlineData("""{"e":null}""", """{"a":1}""", """{"e":null,"a":1}""")]
        [InlineData("""{}""", """{"a":{"bb":{"ccc":null}}}""", """{"a":{"bb":{}}}""")]
        public void Apply_follows_the_standard(string target, string patch, string result) =>
            Same(result, JsonMergePatch.Apply(Parse(target), Parse(patch)));

        [Theory]
        [InlineData("""{"a":1,"b":{"c":2,"d":3}}""", """{"a":1,"b":{"c":2,"d":3}}""", """{}""")]
        [InlineData("""{"a":1,"b":{"c":2,"d":3}}""", """{"a":1,"b":{"c":2,"d":4}}""", """{"b":{"d":4}}""")]
        [InlineData("""{"rules":{"PE001":"off","BP001":"error"}}""", """{"rules":{"BP001":"error"}}""", """{"rules":{"PE001":null}}""")]
        [InlineData("""{"rules":{}}""", """{"rules":{"PE001":"off"}}""", """{"rules":{"PE001":"off"}}""")]
        [InlineData("""{"a":1}""", """{"a":{"b":1}}""", """{"a":{"b":1}}""")]
        public void Diff_holds_only_what_changed_and_leads_from_one_to_the_other(string from, string to, string patch)
        {
            var diff = JsonMergePatch.Diff(Parse(from), Parse(to));
            Same(patch, diff);
            Same(to, JsonMergePatch.Apply(Parse(from), diff));
        }

        [Fact]
        public void Combine_keeps_the_later_value_and_the_removals_of_both()
        {
            var both = JsonMergePatch.Combine(Parse("""{"q":{"rows":1,"wait":5},"r":{"A":null,"B":"off"}}"""), Parse("""{"q":{"rows":2},"r":{"B":null,"A":"error"}}"""));
            Same("""{"q":{"rows":2,"wait":5},"r":{"A":"error","B":null}}""", both);
        }
    }
}
