using System.Text.Json;

namespace ZStack.Extensions.Tests;

public sealed class ObjectDiffTests
{
    [Fact]
    public void PreviewReturnsReadOnlyMappedSnapshotWithoutReadingIgnoredProperties()
    {
        var left = new Profile { Id = 1, Status = 0, Tags = ["a"] };
        var right = new Profile { Id = 2, Status = 1, Tags = ["b"] };
        var diff = left.Diff(right);
        Assert.True(diff.HasChange);
        Assert.True(diff.Contains(nameof(Profile.Status)));
        Assert.False(diff.Contains("status"));
        Assert.False(diff.Contains(nameof(Profile.Id)));
        Assert.Equal(typeof(Profile), diff.Type);
        Assert.Collection(diff.Items,
            item =>
            {
                Assert.Equal(nameof(Profile.Status), item.Property.Name);
                Assert.Equal("停用", item.OriginValue);
                Assert.Equal("启用", item.CurrentValue);
            },
            item =>
            {
                Assert.Equal(nameof(Profile.Tags), item.Property.Name);
                Assert.Equal("[\"a\"]", item.OriginValue);
                Assert.Equal("[\"b\"]", item.CurrentValue);
            });
        Assert.Equal(0, left.Status);
        Assert.Equal("a", Assert.Single(left.Tags));
        right.Tags[0] = "changed";
        Assert.Equal("[\"b\"]", diff.Items[1].CurrentValue);
        Assert.Throws<NotSupportedException>(() => ((IList<ValueDiffItem>)diff.Items).Clear());
    }

    [Fact]
    public void ExplicitUpdateCopiesOnlyChangedOriginalValues()
    {
        var left = new Profile { Id = 1, Status = 0 };
        var right = new Profile { Id = 2, Status = 1, Tags = ["b"] };
        var diff = left.Diff(right, updateValue: true);
        Assert.Equal(1, left.Id);
        Assert.Equal(1, left.Status);
        Assert.Same(right.Tags, left.Tags);
        Assert.Equal("停用", diff.Items[0].OriginValue);
        Assert.Equal("启用", diff.Items[0].CurrentValue);
        Assert.False(left.Diff(right).HasChange);
    }

    [Fact]
    public void UnmarkedClassRequiresPerPropertyOptInAndNullIsDistinctFromEmpty()
    {
        var left = new Partial { Name = null, Unmarked = "old" };
        var right = new Partial { Name = "", Unmarked = "new" };
        var change = Assert.Single(left.Diff(right, updateValue: true).Items);
        Assert.Equal("无", change.OriginValue);
        Assert.Equal("空", change.CurrentValue);
        Assert.Equal("", left.Name);
        Assert.Equal("old", left.Unmarked);
        Assert.False(new { X = 1 }.Diff(new { X = 2 }).HasChange);
    }

    [Fact]
    public void ClassExclusionAllowsAnExplicitPropertyAndMappingsNeverCascade()
    {
        var original = new OptIn { Code = 1 };
        var item = Assert.Single(original.Diff(new OptIn { Code = 2 }).Items);
        Assert.Equal("2", item.OriginValue);
        Assert.Equal("3", item.CurrentValue);
        Assert.Throws<InvalidOperationException>(() => new InvalidMappings().Diff(new InvalidMappings()));
    }

    [Fact]
    public void JsonComparisonIgnoresObjectOrderAndNumericSpellingButKeepsArrayOrder()
    {
        var left = new Data { Value = JsonElement.Parse("""{"a":1,"b":[2,3]}""") };
        var right = new Data { Value = JsonElement.Parse("""{"b":[2,3],"a":1.0}""") };
        Assert.False(left.Diff(right).HasChange);
        right.Value = JsonElement.Parse("""{"a":1,"b":[3,2]}""");
        Assert.True(left.Diff(right).HasChange);
        var change = Assert.Single(left.Diff(new Data(), updateValue: true).Items);
        Assert.Null(change.CurrentValue);
        Assert.Null(left.Value);
    }

    [Fact]
    public void OrdinaryValuesUseEqualityAndDoNotCollapseOnMatchingText()
    {
        var first = new Unmapped { Item = new object() };
        var second = new Unmapped { Item = new object() };
        var change = Assert.Single(first.Diff(second).Items);
        Assert.Equal(change.OriginValue, change.CurrentValue);
        Assert.False(first.Diff(first).HasChange);
    }

    [Fact]
    public void EveryGetterIsEvaluatedOnceAndUnchangedPropertiesAreNeverWritten()
    {
        var left = new Tracker("old");
        var right = new Tracker("new");
        left.Diff(right, updateValue: true);
        Assert.Equal(1, left.Reads);
        Assert.Equal(1, right.Reads);
        Assert.Equal(1, left.Writes);
        Assert.Equal(0, right.Writes);
        left.Diff(right, updateValue: true);
        Assert.Equal(1, left.Writes);
    }

    [Fact]
    public void ReadOnlyChangesAndInvalidJsonFailBeforeAnySetterRuns()
    {
        var entity = new Protected(0);
        var different = new Protected(1) { First = 1 };
        Assert.True(entity.Diff(different).HasChange);
        Assert.Throws<InvalidOperationException>(() => entity.Diff(different, updateValue: true));
        Assert.Throws<InvalidOperationException>(() => entity.Diff(new Protected(0) { First = 1, Init = 1 }, true));
        Assert.Throws<InvalidOperationException>(() => entity.Diff(Protected.WithPrivateChange(), true));
        Assert.Equal(0, entity.First);

        var left = new Data();
        var cycle = new Data { First = 1 };
        cycle.Value = cycle;
        Assert.Throws<JsonException>(() => left.Diff(cycle, updateValue: true));
        Assert.Equal(0, left.First);
    }

    [Fact]
    public void RejectsNullMixedTypesAndBoxedValueTypes()
    {
        Assert.Throws<ArgumentNullException>(() => ObjectExtensions.Diff(null!, new Profile()));
        Assert.Throws<ArgumentNullException>(() => new Profile().Diff(null!));
        Assert.Throws<ArgumentException>(() => new Profile().Diff(new Partial()));
        Assert.Throws<ArgumentException>(() => 1.Diff(2, updateValue: true));
    }

    [Fact]
    public void IndependentComparisonsShareOnlyReflectionMetadata()
    {
        Parallel.For(1, 128, new ParallelOptions
        {
            CancellationToken = TestContext.Current.CancellationToken
        }, i =>
        {
            var target = new Unmapped();
            var item = Assert.Single(target.Diff(new Unmapped { Item = i }, updateValue: true).Items);
            Assert.Equal(i, target.Item);
            Assert.Null(item.OriginValue);
            Assert.Equal(i.ToString(System.Globalization.CultureInfo.InvariantCulture), item.CurrentValue);
        });
    }

    [Updateable]
    private sealed class Profile
    {
        [Updateable(IsIgnore = true)]
        public int Id { get; set; }

        [ValueMapping(0, "停用"), ValueMapping(1, "启用")]
        public int Status { get; set; }

        [Updateable(IsJson = true)]
        public string[] Tags { get; set; } = [];

        [Updateable(IsIgnore = true)]
        public string Secret => throw new InvalidOperationException();

        public string this[int index] => throw new InvalidOperationException();
        public static string Static => throw new InvalidOperationException();
        public string Hidden { private get => throw new InvalidOperationException(); set { } }
    }

    private sealed class Partial
    {
        [Updateable, ValueMapping(null, "无"), ValueMapping("", "空")]
        public string? Name { get; set; }
        public string? Unmarked { get; set; }
    }

    [Updateable(IsIgnore = true)]
    private sealed class OptIn
    {
        [Updateable, ValueMapping(1, 2), ValueMapping(2, 3)]
        public int Code { get; set; }
        public int Ignored => throw new InvalidOperationException();
    }

    private sealed class InvalidMappings
    {
        [Updateable, ValueMapping(1, 2), ValueMapping("1", 3)]
        public int Code { get; set; }
    }

    [Updateable(IsJson = true)]
    private sealed class Data
    {
        public int First { get; set; }
        public object? Value { get; set; }
    }

    private sealed class Unmapped
    {
        [Updateable]
        public object? Item { get; set; }
    }

    private sealed class Tracker(string initial)
    {
        private string _value = initial;
        public int Reads { get; private set; }
        public int Writes { get; private set; }

        [Updateable]
        public string Value
        {
            get
            {
                Reads++;
                return _value;
            }
            set
            {
                Writes++;
                _value = value;
            }
        }
    }

    [Updateable]
    private sealed class Protected(int readOnly)
    {
        public int First { get; set; }
        public int Init { get; init; }
        public int NonPublic { get; private set; }
        public int ReadOnly => readOnly;
        public static Protected WithPrivateChange() => new(0) { First = 1, NonPublic = 1 };
    }
}
