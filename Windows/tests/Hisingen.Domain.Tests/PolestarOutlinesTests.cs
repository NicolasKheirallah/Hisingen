using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class PolestarOutlinesTests
{
    [TestMethod]
    [DataRow("Polestar 2", "polestar_outline.svg")]
    [DataRow("POLESTAR 3", "Polestar3silhouette.svg")]
    [DataRow("Polestar 4 Long range", "Polestar4silhouette.svg")]
    public void KnownModelsHaveTheirOwnOutline(string model, string asset) =>
        Assert.AreEqual(asset, PolestarOutlines.AssetFor(model));

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("EX30")]
    [DataRow("Polestar 5")]
    [DataRow("Polestar 20")]
    public void OtherModelsDrawNoOutline(string? model) =>
        Assert.IsNull(PolestarOutlines.AssetFor(model));
}
