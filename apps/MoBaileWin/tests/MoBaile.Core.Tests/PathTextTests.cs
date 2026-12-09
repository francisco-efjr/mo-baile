using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

[TestClass]
public sealed class PathTextTests
{
    [TestMethod]
    public void Caminho_do_Windows_vale_em_qualquer_sistema()
    {
        Assert.AreEqual("p1.png", PathText.FileName(@"C:\specs\prints\p1.png"));
        Assert.AreEqual("p1", PathText.FileNameWithoutExtension(@"C:\specs\prints\p1.png"));
        Assert.AreEqual(@"C:\specs\prints", PathText.DirectoryName(@"C:\specs\prints\p1.png"));
        Assert.AreEqual(@"C:\specs\prints\p1.png", PathText.Combine(@"C:\specs\prints\", "p1.png"));
    }

    [TestMethod]
    public void Caminho_POSIX_e_vazio()
    {
        Assert.AreEqual("spec.json", PathText.FileName("/Users/qa/spec.json"));
        Assert.AreEqual("/Users/qa/prints/a.png", PathText.Combine("/Users/qa/prints", "a.png"));
        Assert.AreEqual(string.Empty, PathText.FileName(null));
        Assert.IsNull(PathText.DirectoryName("solto.txt"));
        Assert.AreEqual(".oculto", PathText.FileNameWithoutExtension(".oculto"));
    }
}
