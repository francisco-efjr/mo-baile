using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Hierarquia (copiar, gravar como passo) e a tela Page Objects (árvore, editores, salvar).</summary>
[TestClass]
public sealed class PageObjectsTests
{
    private static readonly UiElement Botao = new()
    {
        Tag = "android.widget.Button", ClassName = "android.widget.Button", ResourceId = "com.app:id/entrar",
        Text = "Entrar", Clickable = true, Bounds = [100, 200, 300, 260], Platform = "android",
    };

    private static object Tree(params string[] files) => new
    {
        root = @"C:\Users\x\Documents\Mo baile", name = "Mo baile", exists = true, truncated = false,
        nodes = files.GroupBy(f => f.Split('/')[0]).Select(g => new
        {
            name = g.Key, path = g.Key, kind = "dir",
            children = g.Select(f => new { name = f.Split('/')[1], path = f, kind = "file" }).ToArray(),
        }).ToArray(),
    };

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls)> ConnectAsync(
        Func<string, JsonElement, object?>? extra = null, string[]? files = null)
    {
        var calls = new ConcurrentQueue<(string, JsonElement)>();
        var engine = new FakeEngine((m, p) =>
        {
            if (m == "engine.hello")
            {
                return FakeEngine.Hello();
            }

            calls.Enqueue((m, p));
            if (extra?.Invoke(m, p) is { } custom)
            {
                return custom;
            }

            return m switch
            {
                "session.select_device" => new { platform = "android", device_id = "emulator-5554" },
                "engine.info" => new { version = "3.34.0", page_objects_key = "login" },
                "workspace.tree" => Tree(files ?? []),
                "workspace.read" => new
                {
                    path = p.GetProperty("path").GetString(), text = "# disco\n", encoding = "UTF-8", line_separator = "CRLF",
                    bom = true, read_only = false, size = 8, mtime_ns = 111L,
                },
                "workspace.write" => new { path = p.GetProperty("path").GetString(), saved = true, bytes = 10, mtime_ns = 222L },
                "codegen.save" => new { saved = true, paths = new[] { "a", "b" }, directory = @"C:\Users\x\Documents\Mo baile" },
                "codegen.record" => new
                {
                    var_name = "btn_entrar", object_code = "    btn_entrar = (AppiumBy.ID, \"com.app:id/entrar\")",
                    action_code = "    def tocar_btn_entrar(self):\n        self.tap(self.loc.btn_entrar)",
                    element = new { tag = "android.widget.Button", class_name = "android.widget.Button", resource_id = "com.app:id/entrar", bounds = new[] { 100, 200, 300, 260 }, platform = "android" },
                    step_count = 3, step_num = 3, strategy = "id",
                    alternatives = new[] { new { strategy = "id", value = "com.app:id/entrar", matches = 1, why = "identificador" } },
                },
                "codegen.steps" => new
                {
                    steps = new[]
                    {
                        new { step_num = 1, action_type = "click", var_name = "btn_entrar", element_name = "Entrar", class_name = "Button", strategy = "id", locator_value = "com.app:id/entrar", coords = new[] { 200, 230 }, input_text = (string?)null },
                        new { step_num = 2, action_type = "input", var_name = "campo_senha", element_name = "", class_name = "EditText", strategy = "position", locator_value = "", coords = new[] { 50, 60 }, input_text = (string?)"segredo" },
                    },
                },
                _ => new { },
            };
        });
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() => session.IsReady);
        await session.SelectDeviceAsync("android", "emulator-5554");
        return (engine, session, calls);
    }

    private static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Count(c => c.Method == method);

    // ---- Hierarquia ----

    [TestMethod]
    public void Copiar_xpath_localizador_e_atributos_iguais_ao_mac()
    {
        Assert.AreEqual("//android.widget.Button[@resource-id=\"com.app:id/entrar\"]", Botao.XPath());
        Assert.AreEqual("com.app:id/entrar", Botao.LocatorValue());
        var ios = new UiElement { ClassName = "XCUIElementTypeButton", Text = "Entrar", Platform = "ios" };
        Assert.AreEqual("//XCUIElementTypeButton[@label=\"Entrar\"]", ios.XPath());
        Assert.AreEqual("Entrar", ios.LocatorValue());
        Assert.AreEqual("//android.view.View", new UiElement { ClassName = "android.view.View" }.XPath());
        Assert.AreEqual(
            "type: android.widget.Button\nname: com.app:id/entrar\nlabel: Entrar\nbounds: [100,200][300,260]\ncenter: [200,230]\nclickable: true",
            Botao.AttributesText());
        Assert.AreEqual("label: —", new UiElement().AttributesText().Split('\n')[2]);
    }

    [TestMethod]
    public async Task Gravar_como_passo_manda_o_centro_e_a_estrategia_escreve_os_editores_e_toca()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var pageObjects = new PageObjectState { Strategy = "xpath" };
            var mirror = new MirrorViewModel(session, pageObjects);
            Assert.IsFalse(mirror.RecordSelectedCommand.CanExecute(null), "sem elemento escolhido");
            mirror.Selected = Botao;
            Assert.IsTrue(mirror.RecordSelectedCommand.CanExecute(null));

            await mirror.RecordSelectedCommand.ExecuteAsync(null);

            var record = calls.Single(c => c.Method == "codegen.record").Params;
            Assert.AreEqual(200, record.GetProperty("x").GetInt32());
            Assert.AreEqual(230, record.GetProperty("y").GetInt32());
            Assert.AreEqual("xpath", record.GetProperty("strategy").GetString());
            var methods = calls.Select(c => c.Method).Where(m => m is "codegen.record" or "input.tap").ToArray();
            CollectionAssert.AreEqual(new[] { "codegen.record", "input.tap" }, methods, "grava primeiro, toca depois");

            StringAssert.Contains(pageObjects.LocatorsCode, "btn_entrar = (AppiumBy.ID");
            StringAssert.Contains(pageObjects.ActionsCode, "def tocar_btn_entrar(self):\n");
            Assert.AreEqual("Passo 3 gravado: btn_entrar · ID · com.app:id/entrar", pageObjects.LastRecordedSummary);
            Assert.IsTrue(pageObjects.IsDirty);
        }
    }

    [TestMethod]
    public async Task Gravar_que_falha_nao_toca_no_aparelho()
    {
        var (engine, session, calls) = await ConnectAsync(extra: (m, _) =>
            m == "codegen.record" ? throw new FakeError("invalid_input", "Nenhuma hierarquia carregada. Chame hierarchy.dump antes.") : null);
        await using (engine)
        {
            var mirror = new MirrorViewModel(session) { Selected = Botao };
            await mirror.RecordSelectedCommand.ExecuteAsync(null);
            StringAssert.Contains(mirror.Error, "hierarquia");
            Assert.AreEqual(0, Count(calls, "input.tap"));
            Assert.IsTrue(mirror.PageObjects.IsEmpty);
        }
    }

    // ---- Page Objects ----

    [TestMethod]
    public async Task Arvore_e_chave_do_page_object()
    {
        var (engine, session, _) = await ConnectAsync(files: ["pages/login.py", "flows/f.yaml"]);
        await using (engine)
        {
            var ws = new WorkspaceViewModel(session, new PageObjectState());
            await ws.RefreshAsync();
            Assert.AreEqual("login", ws.PageObjectsKey);
            Assert.AreEqual("pages/login.py", ws.ActionsPath);
            Assert.AreEqual(2, ws.Tree.Count);
            Assert.IsNull(ws.TreeEmptyText);
        }
    }

    [TestMethod]
    public async Task Abrir_editar_e_salvar_um_arquivo_mantendo_separador_e_bom()
    {
        var (engine, session, calls) = await ConnectAsync(files: ["flows/f.yaml"]);
        await using (engine)
        {
            var ws = new WorkspaceViewModel(session, new PageObjectState());
            await ws.RefreshAsync();
            await ws.OpenAsync("flows/f.yaml");
            await ws.OpenAsync("flows/f.yaml");
            Assert.AreEqual(1, ws.OpenFiles.Count, "abrir de novo só traz a aba para a frente");
            var doc = ws.ActiveFile!;
            Assert.IsFalse(doc.IsDirty);
            Assert.IsFalse(ws.HasUnsavedChanges);

            doc.Text = "# mudou\r\n";
            Assert.IsTrue(doc.IsDirty);
            Assert.AreEqual("• f.yaml", doc.TabTitle);
            Assert.IsTrue(ws.HasUnsavedChanges);
            Assert.IsFalse(ws.Close(doc), "suja não fecha sem perguntar");

            Assert.AreEqual(SaveOutcome.Saved, await ws.SaveActiveAsync());
            var write = calls.Single(c => c.Method == "workspace.write").Params;
            Assert.AreEqual("# mudou\n", write.GetProperty("text").GetString(), "texto vai com \\n");
            Assert.AreEqual("CRLF", write.GetProperty("line_separator").GetString());
            Assert.IsTrue(write.GetProperty("bom").GetBoolean());
            Assert.AreEqual(111L, write.GetProperty("expected_mtime_ns").GetInt64());
            Assert.IsFalse(doc.IsDirty);
            Assert.AreEqual(222L, doc.File.MtimeNs);
            Assert.IsTrue(ws.Close(doc));
            Assert.IsTrue(ws.IsPageObjectActive);
        }
    }

    [TestMethod]
    public async Task Arquivo_que_mudou_no_disco_pergunta_e_sobrescreve_ou_recarrega()
    {
        var (engine, session, calls) = await ConnectAsync(
            extra: (m, p) => m == "workspace.write" && p.TryGetProperty("expected_mtime_ns", out _)
                ? throw new FakeError("file_changed", "O arquivo mudou no disco depois de aberto.")
                : null,
            files: ["flows/f.yaml"]);
        await using (engine)
        {
            var ws = new WorkspaceViewModel(session, new PageObjectState());
            await ws.OpenAsync("flows/f.yaml");
            var doc = ws.ActiveFile!;
            doc.Text = "meu";
            Assert.AreEqual(SaveOutcome.Conflict, await ws.SaveActiveAsync());
            Assert.IsTrue(doc.HasConflict);
            Assert.IsTrue(doc.IsDirty);
            Assert.IsFalse(ws.HasError, "conflito é pergunta, não erro");

            Assert.AreEqual(SaveOutcome.Saved, await ws.SaveActiveAsync(overwrite: true));
            Assert.IsFalse(calls.Last(c => c.Method == "workspace.write").Params.TryGetProperty("expected_mtime_ns", out _));
            Assert.IsFalse(doc.HasConflict);

            doc.Text = "de novo";
            await ws.ReloadAsync(doc);
            Assert.AreEqual("# disco\n", doc.Text);
            Assert.IsFalse(doc.IsDirty);
        }
    }

    [TestMethod]
    public async Task Salvar_page_object_confirma_antes_de_substituir_arquivo_do_disco()
    {
        var (engine, session, calls) = await ConnectAsync(files: ["pages/login.py"]);
        await using (engine)
        {
            var po = new PageObjectState();
            var ws = new WorkspaceViewModel(session, po);
            await ws.RefreshAsync();
            Assert.AreEqual(SaveOutcome.Nothing, await ws.SavePageObjectAsync(), "editores vazios");

            po.ActionsCode = "class LoginPage:\n    pass\n";
            Assert.AreEqual(SaveOutcome.NeedsOverwriteConfirm, await ws.SaveActiveAsync());
            Assert.AreEqual(0, Count(calls, "codegen.save"));

            Assert.AreEqual(SaveOutcome.Saved, await ws.SaveActiveAsync(overwrite: true));
            var save = calls.Single(c => c.Method == "codegen.save").Params;
            Assert.AreEqual("login", save.GetProperty("key").GetString());
            Assert.AreEqual("class LoginPage:\n    pass\n", save.GetProperty("actions_code").GetString());
            Assert.IsFalse(po.IsDirty);
            StringAssert.StartsWith(ws.Notice, "Salvo em");

            po.ActionsCode += "# mais\n";
            Assert.AreEqual(SaveOutcome.Saved, await ws.SaveActiveAsync(), "depois de salvar, não pergunta de novo");
        }
    }

    [TestMethod]
    public async Task Abrir_o_arquivo_do_page_object_carrega_os_editores_da_sessao()
    {
        var (engine, session, calls) = await ConnectAsync(files: ["pages/login.py", "locators/login.py"]);
        await using (engine)
        {
            var po = new PageObjectState();
            var ws = new WorkspaceViewModel(session, po);
            await ws.RefreshAsync();
            await ws.OpenAsync("locators/login.py");
            Assert.IsTrue(ws.IsPageObjectActive);
            Assert.IsTrue(ws.ShowLocators);
            Assert.AreEqual(0, ws.OpenFiles.Count, "não abre aba: vai para os editores do Page Object");
            Assert.AreEqual("# disco\n", po.ActionsCode);
            Assert.AreEqual("# disco\n", po.LocatorsCode);
            Assert.IsFalse(po.IsDirty);

            po.ActionsCode = "# gravado agora\n";
            await ws.OpenAsync("pages/login.py");
            Assert.AreEqual("# gravado agora\n", po.ActionsCode, "editor com conteúdo não é trocado pelo disco");
            Assert.AreEqual(2, Count(calls, "workspace.read"));
            Assert.AreEqual(SaveOutcome.Saved, await ws.SaveActiveAsync(), "veio do disco: salva sem perguntar");
        }
    }

    [TestMethod]
    public async Task Estrutura_lista_os_passos_sem_mostrar_o_texto_digitado_e_limpar_zera_tudo()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var po = new PageObjectState { ActionsCode = "x" };
            var ws = new WorkspaceViewModel(session, po);
            await ws.LoadStepsCommand.ExecuteAsync(null);
            Assert.AreEqual(2, ws.Steps.Count);
            Assert.AreEqual("Tocar", ws.Steps[0].ActionLabel);
            Assert.AreEqual("(50, 60)", ws.Steps[1].SelectorLabel);
            var resumo = ws.StructureSummary();
            StringAssert.StartsWith(resumo, $"{WorkspaceViewModel.DefaultKey} · 2 passos");
            Assert.IsFalse(resumo.Contains("segredo", StringComparison.Ordinal), "texto digitado nunca aparece");

            await ws.ClearCommand.ExecuteAsync(null);
            Assert.AreEqual(1, Count(calls, "codegen.reset"));
            Assert.IsTrue(po.IsEmpty);
            Assert.AreEqual(0, ws.Steps.Count);
        }
    }

    [TestMethod]
    public async Task Salvar_tudo_antes_de_sair()
    {
        var (engine, session, calls) = await ConnectAsync(files: ["flows/a.yaml", "flows/b.yaml"]);
        await using (engine)
        {
            var po = new PageObjectState();
            var ws = new WorkspaceViewModel(session, po);
            await ws.RefreshAsync();
            await ws.OpenAsync("flows/a.yaml");
            await ws.OpenAsync("flows/b.yaml");
            ws.OpenFiles[0].Text = "1";
            po.LocatorsCode = "L";
            Assert.IsTrue(ws.HasUnsavedChanges);
            Assert.IsTrue(await ws.SaveAllAsync());
            Assert.IsFalse(ws.HasUnsavedChanges);
            Assert.AreEqual(1, Count(calls, "workspace.write"), "só o que estava sujo");
            Assert.AreEqual(1, Count(calls, "codegen.save"));

            ws.OpenFiles[1].Text = "2";
            ws.DiscardOpenFiles();
            Assert.AreEqual(1, ws.OpenFiles.Count);
            Assert.IsFalse(ws.HasUnsavedChanges);
        }
    }

    // ---- Realce ----

    [TestMethod]
    public void Realce_de_python_marca_cada_tipo_e_ignora_o_que_esta_em_string()
    {
        const string code = "@dataclass\nclass P:\n    def tocar(self, n=1):\n        # if aqui é comentário\n        print(\"if\", 42)\n    \"\"\"doc\"\"\"\n";
        var spans = PythonHighlighter.Tokenize(code);
        string Of(PyToken kind) => string.Join("|", spans.Where(s => s.Kind == kind).Select(s => code.Substring(s.Start, s.Length)));
        Assert.AreEqual("@dataclass", Of(PyToken.Decorator));
        Assert.AreEqual("class|def", Of(PyToken.Keyword), "o if do comentário e da string não conta");
        Assert.AreEqual("tocar", Of(PyToken.Function));
        Assert.AreEqual("self", Of(PyToken.Self));
        Assert.AreEqual("n", Of(PyToken.Argument));
        Assert.AreEqual("1|42", Of(PyToken.Number));
        Assert.AreEqual("print", Of(PyToken.Builtin));
        Assert.AreEqual("\"if\"", Of(PyToken.String));
        Assert.AreEqual("# if aqui é comentário", Of(PyToken.Comment));
        Assert.AreEqual("\"\"\"doc\"\"\"", Of(PyToken.Docstring));
        for (var i = 1; i < spans.Count; i++)
        {
            Assert.IsGreaterThanOrEqualTo(spans[i - 1].Start + spans[i - 1].Length, spans[i].Start, "sem sobreposição");
        }

        Assert.AreEqual((3, 9), PythonHighlighter.LineColumn(code.Replace("\n", "\r", StringComparison.Ordinal), code.IndexOf("tocar", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Docstring_aberta_vai_ate_o_fim_sem_quebrar()
    {
        var spans = PythonHighlighter.Tokenize("x = 1\n\"\"\"aberta\nsem fim");
        Assert.AreEqual(PyToken.Docstring, spans[^1].Kind);
        Assert.IsEmpty(PythonHighlighter.Tokenize(string.Empty));
    }
}
