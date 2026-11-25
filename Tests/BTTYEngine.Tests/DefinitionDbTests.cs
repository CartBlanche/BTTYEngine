using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using Xunit;

namespace BTTYEngine.Tests
{
    public class DefinitionDbTests
    {
        const string Good = @"{
          // comments and trailing commas are allowed
          ""elements"": [ {""id"":""fire"",""tags"":[""hot""]}, {""id"":""water"",""tags"":[""wet""]}, ],
          ""materials"": [
            {""id"":""grass"",""tags"":[""organic""],""flammability"":0.6,""burnTicks"":240,""burnsInto"":""ash""},
            {""id"":""ash""},
            {""id"":""stone""}
          ],
          ""rules"": [
            {""id"":""fire-grass"",""source"":""fire"",""target"":""grass"",""effect"":""ignite"",""chance"":0.3},
            {""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""}
          ]
        }";

        static Stream S(string json) => new MemoryStream(Encoding.UTF8.GetBytes(json));
        static LoadResult<DefinitionDb> Load(params string[] jsons) =>
            DefinitionDb.Load(jsons.Select((j, i) => ($"f{i}.json", S(j))).ToArray());

        [Fact]
        public void LoadsValidFile()
        {
            var r = Load(Good);
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            var db = r.Value;
            Assert.Equal(3, db.Materials.Count);
            Assert.Equal(2, db.Elements.Count);
            Assert.Equal(2, db.Rules.Count);
            Assert.True(db.TryMaterial("grass", out var grass));
            Assert.Equal(240, grass.BurnTicks);
            Assert.Equal("ash", db.Material(grass.BurnsInto).Name);
        }

        [Fact]
        public void IdsAreOrdinalSortedAndStartAtOne()
        {
            var db = Load(Good).Value;
            Assert.Equal(new[] { "ash", "grass", "stone" }, db.Materials.Select(m => m.Name));
            Assert.Equal(new byte[] { 1, 2, 3 }, db.Materials.Select(m => m.Id));
            Assert.Null(db.Material(0));
            Assert.Null(db.Material(4));
        }

        [Fact]
        public void IdsDoNotDependOnFileSplitOrOrder()
        {
            var a = Load(Good).Value;
            var b = Load(
                @"{""materials"":[{""id"":""stone""},{""id"":""ash""}],""elements"":[{""id"":""water"",""tags"":[""wet""]}]}",
                @"{""elements"":[{""id"":""fire"",""tags"":[""hot""]}],""materials"":[{""id"":""grass"",""tags"":[""organic""],""flammability"":0.6,""burnTicks"":240,""burnsInto"":""ash""}],
                   ""rules"":[{""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""},{""id"":""fire-grass"",""source"":""fire"",""target"":""grass"",""effect"":""ignite"",""chance"":0.3}]}").Value;
            Assert.Equal(a.Materials.Select(m => (m.Name, m.Id, m.Tags)), b.Materials.Select(m => (m.Name, m.Id, m.Tags)));
            Assert.Equal(a.Elements.Select(m => (m.Name, m.Id, m.Tags)), b.Elements.Select(m => (m.Name, m.Id, m.Tags)));
        }

        [Fact]
        public void TagsAreABitset()
        {
            var db = Load(Good).Value;
            db.TryMaterial("grass", out var grass);
            db.TryElement("fire", out var fire);
            Assert.NotEqual(0UL, grass.Tags & db.TagMask("organic"));
            Assert.Equal(0UL, grass.Tags & db.TagMask("hot"));
            Assert.NotEqual(0UL, fire.Tags & db.TagMask("hot"));
            Assert.Throws<System.ArgumentException>(() => db.TagMask("nope"));
        }

        [Fact]
        public void Rule3RejectsMaterialSource()
        {
            var r = Load(@"{""elements"":[{""id"":""fire""}],""materials"":[{""id"":""grass""},{""id"":""wood""}],
                ""rules"":[{""id"":""grass-wood"",""source"":""grass"",""target"":""wood"",""effect"":""ignite""}]}");
            Assert.False(r.Ok);
            Assert.Null(r.Value);
            Assert.Contains(r.Diagnostics, d => d.Code == "RULE3" && d.Severity == Severity.Error);
        }

        [Theory]
        [InlineData(@"{""materials"":[{""id"":""a""},{""id"":""a""}]}", "DEF003")]
        [InlineData(@"{""materials"":[{""id"":""""}]}", "DEF002")]
        [InlineData(@"{""materials"":[{""id"":""x""}],""elements"":[{""id"":""x""}]}", "DEF004")]
        [InlineData(@"{""materials"":[{""id"":""a"",""flammability"":2}]}", "DEF010")]
        [InlineData(@"{""materials"":[{""id"":""a"",""burnTicks"":-1}]}", "DEF011")]
        [InlineData(@"{""materials"":[{""id"":""a"",""burnsInto"":""zzz""}]}", "DEF013")]
        [InlineData(@"{""elements"":[{""id"":""e""}],""rules"":[{""id"":""r"",""source"":""e"",""target"":""nope"",""effect"":""x""}]}", "DEF025")]
        [InlineData(@"{""elements"":[{""id"":""e""}],""rules"":[{""id"":""r"",""source"":""ghost"",""target"":""e"",""effect"":""x""}]}", "DEF024")]
        [InlineData(@"{""elements"":[{""id"":""e""}],""rules"":[{""id"":""r"",""source"":""e"",""target"":""e"",""effect"":""x"",""chance"":1.5}]}", "DEF023")]
        [InlineData(@"{""elements"":[{""id"":""e""}],""rules"":[{""id"":""r"",""source"":""e"",""target"":""e""}]}", "DEF022")]
        [InlineData(@"{ not json", "DEF001")]
        public void ReportsErrors(string json, string code)
        {
            var r = Load(json);
            Assert.False(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.Code == code);
        }

        [Fact]
        public void FlammableWithZeroBurnTicksIsOnlyAWarning()
        {
            var r = Load(@"{""materials"":[{""id"":""a"",""flammability"":0.5}]}");
            Assert.True(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.Code == "DEF012" && d.Severity == Severity.Warning);
        }

        [Fact]
        public void TooManyTagsIsAnError()
        {
            var tags = string.Join(",", Enumerable.Range(0, 65).Select(i => $"\"t{i}\""));
            var r = Load($@"{{""materials"":[{{""id"":""a"",""tags"":[{tags}]}}]}}");
            Assert.Contains(r.Diagnostics, d => d.Code == "DEF006");
        }

        [Fact]
        public void MaterialPropertiesHaveDocumentedDefaults()
        {
            var m = Load(@"{""materials"":[{""id"":""a""}]}").Value.Materials[0];
            Assert.Equal(1f, m.Absorbency);
            Assert.Equal(0f, m.Porosity);
            Assert.Equal(1000f, m.Density);
        }

        [Fact]
        public void FluidProfilesLoadWithDefaults()
        {
            var r = Load(@"{""elements"":[{""id"":""water""}],""fluids"":[{""id"":""water"",""element"":""water"",""density"":1000},{""id"":""oil"",""density"":850,""spreadIterations"":2,""filmEvaporation"":6,""linearDrag"":4}]}");
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            Assert.Equal(new[] { "oil", "water" }, r.Value.Fluids.Select(f => f.Name));
            Assert.True(r.Value.TryFluid("oil", out var oil));
            Assert.Equal(850f, oil.Density);
            Assert.Equal(2, oil.SpreadIterations);
            Assert.Equal(0, oil.Element);
            r.Value.TryFluid("water", out var water);
            Assert.Equal(3, water.SpreadIterations);   // default
            Assert.Equal("water", r.Value.Element(water.Element).Name);
        }

        [Theory]
        [InlineData(@"{""materials"":[{""id"":""a"",""absorbency"":1.5}]}", "DEF015")]
        [InlineData(@"{""materials"":[{""id"":""a"",""porosity"":-0.1}]}", "DEF016")]
        [InlineData(@"{""materials"":[{""id"":""a"",""density"":0}]}", "DEF017")]
        [InlineData(@"{""fluids"":[{""density"":1000}]}", "DEF030")]
        [InlineData(@"{""fluids"":[{""id"":""w""},{""id"":""w""}]}", "DEF031")]
        [InlineData(@"{""fluids"":[{""id"":""w"",""density"":-1}]}", "DEF032")]
        [InlineData(@"{""fluids"":[{""id"":""w"",""spreadIterations"":9}]}", "DEF033")]
        [InlineData(@"{""fluids"":[{""id"":""w"",""filmEvaporation"":-1}]}", "DEF034")]
        [InlineData(@"{""fluids"":[{""id"":""w"",""linearDrag"":-1}]}", "DEF035")]
        [InlineData(@"{""fluids"":[{""id"":""w"",""element"":""ghost""}]}", "DEF036")]
        public void ReportsPropertyAndFluidErrors(string json, string code)
        {
            var r = Load(json);
            Assert.False(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.Code == code);
        }

        [Fact]
        public void MissingFileIsADiagnosticNotAnException()
        {
            var r = DefinitionDb.LoadFromFiles("/no/such/defs.json");
            Assert.False(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.Code == "DEF000");
        }
    }
}
