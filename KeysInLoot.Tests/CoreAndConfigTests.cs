using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using Microsoft.Extensions.DependencyInjection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Services.Server;
using SPTarkov.Server.Core.Utils;

namespace KeysInLoot.Tests;

public sealed class CoreAndConfigTests
{
    [Fact]
    public void ModMetadata_ShouldSatisfyForgeReverseDnsAndIncompatibilityContract()
    {
        var meta = new ModMetadata();

        Assert.Equal("com.musicmaniac.keysinloot", meta.ModGuid);
        Assert.Matches(new Regex("^[a-z0-9-]+(\\.[a-z0-9-]+)*$"), meta.ModGuid);
        Assert.Equal("KeysInLoot", meta.Name);
        Assert.Matches(new Regex("^[A-Za-z0-9]+$"), meta.Name);
        Assert.Equal("MusicManiac", meta.Author);
        Assert.Matches(new Regex("^[A-Za-z0-9]+$"), meta.Author);
        Assert.Equal("https://github.com/TerribleTurtle/KeysInLoot", meta.Url);
        Assert.Matches(new Regex("^\\d+\\.\\d+\\.\\d+(?:-[0-9A-Za-z.-]+)?$"), BalanceConstants.ModVersion);
        Assert.Equal(BalanceConstants.ModVersion, meta.Version.ToString());
        Assert.Equal("~5.0.0", meta.SptVersion.ToString());
        Assert.True(new SPTarkov.Common.Semver.Implementations.SemanticVersioningSemVer().Satisfies(
            SPTarkov.Server.Core.Utils.ProgramStatics.SPT_VERSION(),
            meta.SptVersion));
        Assert.True(meta.SptVersion.IsSatisfied(new SemanticVersioning.Version("5.0.0")));
        Assert.True(meta.SptVersion.IsSatisfied(new SemanticVersioning.Version("5.0.3")));
        Assert.False(meta.SptVersion.IsSatisfied(new SemanticVersioning.Version("4.1.6")));
        Assert.False(meta.SptVersion.IsSatisfied(new SemanticVersioning.Version("5.1.0")));
        Assert.NotNull(meta.Incompatibilities);
        Assert.Contains("com.keyhunter.spt40", meta.Incompatibilities!);
        Assert.DoesNotContain("com.musicmaniac.keysinloot", meta.Incompatibilities!);
        Assert.Single(meta.Incompatibilities!);
        Assert.NotNull(meta.Contributors);
        Assert.Contains("Solethia", meta.Contributors!);
        Assert.Contains("TerribleTurtle", meta.Contributors!);

        Assembly modAssembly = typeof(ModMetadata).Assembly;
        Version? asmVer = modAssembly.GetName().Version;
        Assert.NotNull(asmVer);
        Assert.Equal(meta.Version.Major, asmVer!.Major);
        Assert.Equal(meta.Version.Minor, asmVer.Minor);
        Assert.Equal(meta.Version.Patch, asmVer.Build);

        string expectedFileVersion = $"{meta.Version.Major}.{meta.Version.Minor}.{meta.Version.Patch}.0";
        AssemblyFileVersionAttribute? fileVerAttr = modAssembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
        Assert.NotNull(fileVerAttr);
        Assert.Equal(expectedFileVersion, fileVerAttr!.Version);

        AssemblyInformationalVersionAttribute? infoVerAttr = modAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Assert.NotNull(infoVerAttr);
        string infoVer = infoVerAttr!.InformationalVersion;
        Assert.True(
            infoVer == BalanceConstants.ModVersion || infoVer.StartsWith(BalanceConstants.ModVersion + "+", StringComparison.Ordinal),
            $"AssemblyInformationalVersion '{infoVer}' must match BalanceConstants.ModVersion '{BalanceConstants.ModVersion}'.");
    }

    [Fact]
    public void ModMetadata_ShouldBeRecoverableByForgeStaticIlScanner()
    {
        string dllPath = typeof(ModMetadata).Assembly.Location;
        Assert.True(File.Exists(dllPath), $"Expected compiled assembly at '{dllPath}'.");

        using FileStream stream = File.OpenRead(dllPath);
        using PEReader peReader = new(stream);
        Assert.True(peReader.HasMetadata);

        MetadataReader metadata = peReader.GetMetadataReader();
        TypeDefinition? modMetaType = null;

        foreach (TypeDefinitionHandle typeHandle in metadata.TypeDefinitions)
        {
            TypeDefinition td = metadata.GetTypeDefinition(typeHandle);
            if (metadata.GetString(td.Name) == nameof(ModMetadata))
            {
                modMetaType = td;
                break;
            }
        }

        Assert.True(modMetaType.HasValue, "ModMetadata type definition was not found in assembly metadata.");
        TypeDefinition type = modMetaType!.Value;
        Assert.Equal(0, (int)(type.Attributes & TypeAttributes.Abstract));

        bool implementsIModMetadata = false;
        foreach (InterfaceImplementationHandle ifaceHandle in type.GetInterfaceImplementations())
        {
            EntityHandle iface = metadata.GetInterfaceImplementation(ifaceHandle).Interface;
            string? ifaceName = iface.Kind switch
            {
                HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)iface).Name),
                HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)iface).Name),
                _ => null,
            };
            if (ifaceName == "IModMetadata")
            {
                implementsIModMetadata = true;
                break;
            }
        }
        Assert.True(implementsIModMetadata, "ModMetadata must directly implement IModMetadata for Forge DllMetadataReader.");

        Dictionary<short, OperandType> operandTypes = [];
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode opCode)
            {
                operandTypes[opCode.Value] = opCode.OperandType;
            }
        }

        string? recoveredGuid = null;
        string? recoveredName = null;
        string? recoveredVersion = null;

        foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
        {
            MethodDefinition method = metadata.GetMethodDefinition(methodHandle);
            if (metadata.GetString(method.Name) != ".ctor" || method.RelativeVirtualAddress == 0)
            {
                continue;
            }

            BlobReader il = peReader.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
            List<object?> stack = [];

            while (il.RemainingBytes > 0)
            {
                int firstByte = il.ReadByte();
                short op = firstByte == 0xFE && il.RemainingBytes > 0 ? (short)(0xFE00 | il.ReadByte()) : (short)firstByte;
                if (!operandTypes.TryGetValue(op, out OperandType operandType))
                {
                    break;
                }

                if (op == 0x00) // nop
                {
                    continue;
                }
                if (op == 0x02) // ldarg.0
                {
                    stack.Add("this");
                }
                else if (op == 0x14) // ldnull
                {
                    stack.Add(null);
                }
                else if (op is >= 0x15 and <= 0x1E) // ldc.i4.m1..ldc.i4.8
                {
                    stack.Add(op - 0x16);
                }
                else if (op == 0x1F) // ldc.i4.s
                {
                    stack.Add((int)il.ReadSByte());
                }
                else if (op == 0x20) // ldc.i4
                {
                    stack.Add(il.ReadInt32());
                }
                else if (op == 0x72) // ldstr
                {
                    Handle h = MetadataTokens.Handle(il.ReadInt32());
                    if (h.Kind == HandleKind.UserString)
                    {
                        stack.Add(metadata.GetUserString((UserStringHandle)h));
                    }
                    else
                    {
                        stack.Clear();
                    }
                }
                else if (op == 0x73) // newobj
                {
                    EntityHandle ctorHandle = MetadataTokens.EntityHandle(il.ReadInt32());
                    if (ctorHandle.Kind == HandleKind.MemberReference)
                    {
                        MemberReference mr = metadata.GetMemberReference((MemberReferenceHandle)ctorHandle);
                        string? parentName = mr.Parent.Kind == HandleKind.TypeReference
                            ? metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)mr.Parent).Name)
                            : null;
                        BlobReader sig = metadata.GetBlobReader(mr.Signature);
                        _ = sig.ReadSignatureHeader();
                        int paramCount = sig.ReadCompressedInteger();

                        if (paramCount <= stack.Count)
                        {
                            List<object?> args = stack.GetRange(stack.Count - paramCount, paramCount);
                            stack.RemoveRange(stack.Count - paramCount, paramCount);

                            if (parentName == "Version" && args.Count >= 1 && args[0] is string verText &&
                                args.Skip(1).All(static a => a is int or null))
                            {
                                stack.Add(verText);
                            }
                            else
                            {
                                stack.Add(new object());
                            }
                        }
                        else
                        {
                            stack.Clear();
                            stack.Add(new object());
                        }
                    }
                    else
                    {
                        stack.Clear();
                        stack.Add(new object());
                    }
                }
                else if (op == 0x7D) // stfld
                {
                    EntityHandle fieldHandle = MetadataTokens.EntityHandle(il.ReadInt32());
                    string? fieldName = fieldHandle.Kind == HandleKind.FieldDefinition
                        ? metadata.GetString(metadata.GetFieldDefinition((FieldDefinitionHandle)fieldHandle).Name)
                        : null;
                    if (stack.Count < 2)
                    {
                        stack.Clear();
                        continue;
                    }
                    object? val = stack[^1];
                    stack.RemoveRange(stack.Count - 2, 2);
                    if (val is string literal)
                    {
                        if (fieldName == "<ModGuid>k__BackingField") recoveredGuid ??= literal;
                        else if (fieldName == "<Name>k__BackingField") recoveredName ??= literal;
                        else if (fieldName == "<Version>k__BackingField") recoveredVersion ??= literal;
                    }
                }
                else
                {
                    if (operandType == OperandType.InlineSwitch)
                    {
                        il.Offset += il.ReadInt32() * 4;
                    }
                    else
                    {
                        il.Offset += operandType switch
                        {
                            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                            OperandType.InlineVar => 2,
                            OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineMethod or
                                OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType or
                                OperandType.ShortInlineR => 4,
                            OperandType.InlineI8 or OperandType.InlineR => 8,
                            _ => 0,
                        };
                    }
                    stack.Clear();
                }
            }
        }

        Assert.Equal(BalanceConstants.ModGuid, recoveredGuid);
        Assert.Equal(BalanceConstants.ModName, recoveredName);
        Assert.Equal(BalanceConstants.ModVersion, recoveredVersion);
    }

    [Fact]
    public void DependencyInjectionAttributes_ShouldUseExplicitSingletonsPrioritiesAndIEnumerable()
    {
        var earlyAttr = typeof(KeysInLootEarlyPlugin).GetCustomAttribute<Injectable>();
        Assert.NotNull(earlyAttr);
        Assert.Equal(OnLoadOrder.HandbookCallbacks - 100, earlyAttr!.TypePriority);
        Assert.Equal(499900, earlyAttr.TypePriority);

        var lateAttr = typeof(KeysInLootLatePlugin).GetCustomAttribute<Injectable>();
        Assert.NotNull(lateAttr);
        Assert.Equal(OnLoadOrder.PostLoad, lateAttr!.TypePriority);
        Assert.Equal(1_000_000, lateAttr.TypePriority);

        var diagAttr = typeof(KeysInLootDiagnosticPlugin).GetCustomAttribute<Injectable>();
        Assert.NotNull(diagAttr);
        Assert.Equal(int.MaxValue, diagAttr!.TypePriority);

        Assert.Null(typeof(ModMetadata).Assembly.GetType("KeysInLoot.KeysInLootPostRagfairPlugin"));
        Assert.Null(typeof(ModMetadata).Assembly.GetType("KeysInLoot.Features.IPostRagfairFeature"));
        Assert.Null(typeof(ModMetadata).Assembly.GetType("KeysInLoot.Features.RagfairOfferReconciler"));

        var routerAttr = typeof(SessionRouteTracker).GetCustomAttribute<Injectable>();
        Assert.NotNull(routerAttr);
        Assert.Equal(InjectionType.Singleton, routerAttr!.InjectionType);
        Assert.Equal(0, routerAttr.TypePriority);

        Type[] singletonServiceTypes =
        [
            typeof(ConfigProvider),
            typeof(BadLuckStateStore),
            typeof(KeyCatalog),
            typeof(SessionRouteTracker),
            typeof(RaidSnapshotProvider),
            typeof(WeightPipeline),
            typeof(EconomyFeature),
            typeof(ContainerGridFeature),
            typeof(ContainerLootFeature),
            typeof(LooseLootFeature),
            typeof(LevelProgressionFeature),
            typeof(HomeMapAffinityFeature),
            typeof(OwnedKeyDampeningFeature),
            typeof(ActiveQuestBoostFeature),
            typeof(WishlistKeyBoostFeature),
            typeof(QuestBadLuckFeature),
            typeof(RaidLootReceiptFeature),
        ];

        foreach (Type t in singletonServiceTypes)
        {
            Assert.True(t.IsPublic, $"Service '{t.FullName}' must be public for SPT DI discovery.");
            var attr = t.GetCustomAttribute<Injectable>();
            Assert.NotNull(attr);
            Assert.Equal(InjectionType.Singleton, attr!.InjectionType);

            Assert.Single(t.GetConstructors());
            foreach (ConstructorInfo ctor in t.GetConstructors())
            {
                foreach (ParameterInfo p in ctor.GetParameters())
                {
                    Assert.False(p.ParameterType.IsArray, $"'{t.Name}' constructor parameter '{p.Name}' uses array '{p.ParameterType.Name}' instead of IEnumerable<T>.");
                }
            }
        }

        foreach (Type pluginType in new[] { typeof(KeysInLootEarlyPlugin), typeof(KeysInLootLatePlugin), typeof(KeysInLootDiagnosticPlugin) })
        {
            foreach (ParameterInfo p in pluginType.GetConstructors().Single().GetParameters())
            {
                Assert.False(p.ParameterType.IsArray, $"'{pluginType.Name}' must inject IEnumerable<T>, never T[].");
            }
        }

        // EconomyFeature must expose a single public DI ctor without unused RagfairOfferService or TradersTable dependencies
        ConstructorInfo econPublicCtor = Assert.Single(typeof(EconomyFeature).GetConstructors());
        Type[] econParamTypes = econPublicCtor.GetParameters().Select(static p => p.ParameterType).ToArray();
        Assert.Equal(
            [
                typeof(IConfigProvider),
                typeof(IKeyCatalog),
                typeof(TemplateTable),
                typeof(TraderConfig),
                typeof(RagfairConfig),
                typeof(ISptLogger<EconomyFeature>)
            ],
            econParamTypes);
        Assert.DoesNotContain(econPublicCtor.GetParameters(), static p => p.HasDefaultValue);
        Assert.DoesNotContain(econParamTypes, static t => t == typeof(TradersTable));
        Assert.Null(typeof(EconomyFeature).GetMethod("ScalePriceDictionary", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));

        // ContainerLootFeature must expose a single public DI ctor requiring SeasonalEventService (no optional default)
        // and must not allocate a 15-null! FallbackInactiveSeasonalItems static fallback; ContainerGridFeature must retire unused MaxCount getters.
        ConstructorInfo containerPublicCtor = Assert.Single(typeof(ContainerLootFeature).GetConstructors());
        ParameterInfo seasonalParam = Assert.Single(
            containerPublicCtor.GetParameters(),
            p => p.ParameterType == typeof(SeasonalEventService));
        Assert.False(seasonalParam.HasDefaultValue, "ContainerLootFeature public DI ctor must require SeasonalEventService without an optional default.");
        Assert.Null(typeof(ContainerLootFeature).GetField("FallbackInactiveSeasonalItems", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
        Assert.Null(typeof(ContainerLootFeature).GetMethod("CreateFallbackInactiveSeasonalSet", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
        Assert.Null(typeof(ContainerGridFeature).GetMethod("GetVanillaMaxCount", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
        Assert.Null(typeof(ContainerGridFeature).GetMethod("GetPostGridMaxCount", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
        Assert.Equal(39, ContainerLootSimulator.CreateTestSeasonalEventService().GetInactiveSeasonalEventItems().Count);

        // KeyCatalog, SessionRouteTracker, and RaidLootReceiptFeature SPT 5.0 public DI constructor contracts
        ConstructorInfo catalogPublicCtor = Assert.Single(typeof(KeyCatalog).GetConstructors());
        Assert.Equal(5, catalogPublicCtor.GetParameters().Length);
        Assert.Contains(catalogPublicCtor.GetParameters(), static p => p.ParameterType == typeof(QuestConfig) && !p.HasDefaultValue);

        ConstructorInfo trackerPublicCtor = Assert.Single(typeof(SessionRouteTracker).GetConstructors());
        Assert.Equal(8, trackerPublicCtor.GetParameters().Length);
        Assert.Contains(trackerPublicCtor.GetParameters(), static p => p.ParameterType == typeof(LocationTable) && !p.HasDefaultValue);

        ConstructorInfo receiptPublicCtor = Assert.Single(typeof(RaidLootReceiptFeature).GetConstructors());
        Assert.Equal(7, receiptPublicCtor.GetParameters().Length);
        Assert.DoesNotContain(receiptPublicCtor.GetParameters(), static p => p.ParameterType == typeof(ProfileActivityService));
        Assert.Null(typeof(RaidLootReceiptFeature).GetMethod("TryReadScavAdjustmentNote", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
    }

    [Fact]
    public void SptDependencyInjectionContainer_ShouldForwardSameSingletonInstancesAcrossInterfacesAndConcreteTypes()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

        using ServiceProvider provider = BuildDiProvider(env, includeRagfairConfig: true, includeSeasonalEventService: true);

        // Verify interface/base registrations resolve to the exact same singleton instances as concrete injections
        Assert.Same(provider.GetRequiredService<ConfigProvider>(), provider.GetRequiredService<IConfigProvider>());
        Assert.Same(provider.GetRequiredService<BadLuckStateStore>(), provider.GetRequiredService<IBadLuckStateStore>());
        Assert.Same(provider.GetRequiredService<KeyCatalog>(), provider.GetRequiredService<IKeyCatalog>());
        Assert.Same(provider.GetRequiredService<RaidSnapshotProvider>(), provider.GetRequiredService<IRaidSnapshotProvider>());
        Assert.Same(provider.GetRequiredService<ContainerGridFeature>(), provider.GetRequiredService<IContainerGridProvider>());

        var startupFeatures = provider.GetRequiredService<IEnumerable<IStartupFeature>>().ToArray();
        Assert.Equal(2, startupFeatures.Length);
        Assert.Same(provider.GetRequiredService<EconomyFeature>(), startupFeatures.OfType<EconomyFeature>().Single());
        Assert.Same(provider.GetRequiredService<ContainerGridFeature>(), startupFeatures.OfType<ContainerGridFeature>().Single());

        var postLoadFeatures = provider.GetRequiredService<IEnumerable<IPostLoadFeature>>().ToArray();
        Assert.Equal(2, postLoadFeatures.Length);
        Assert.Same(provider.GetRequiredService<EconomyFeature>(), postLoadFeatures.OfType<EconomyFeature>().Single());
        Assert.Same(provider.GetRequiredService<ContainerGridFeature>(), postLoadFeatures.OfType<ContainerGridFeature>().Single());

        var locationFeatures = provider.GetRequiredService<IEnumerable<ILocationFeature>>().ToArray();
        Assert.Equal(2, locationFeatures.Length);
        Assert.Same(provider.GetRequiredService<ContainerLootFeature>(), locationFeatures.OfType<ContainerLootFeature>().Single());
        Assert.Same(provider.GetRequiredService<LooseLootFeature>(), locationFeatures.OfType<LooseLootFeature>().Single());

        var weightFeatures = provider.GetRequiredService<IEnumerable<IKeyWeightFeature>>().ToArray();
        Assert.Equal(6, weightFeatures.Length);
        Assert.Contains(weightFeatures, static f => f is WishlistKeyBoostFeature);
        Assert.Contains(weightFeatures, static f => f is QuestBadLuckFeature);

        var staticRouters = provider.GetServices<StaticRouter>().ToArray();
        Assert.NotEmpty(staticRouters);
        Assert.Same(provider.GetRequiredService<SessionRouteTracker>(), staticRouters.OfType<SessionRouteTracker>().Single());

        // Verify all lifecycle entrypoints activate cleanly from the real DI container without RagfairOfferService or TradersTable
        var onLoads = provider.GetRequiredService<IEnumerable<IOnLoad>>().ToArray();
        Assert.Equal(3, onLoads.Length);
        Assert.Contains(onLoads, x => x is KeysInLootEarlyPlugin);
        Assert.Contains(onLoads, x => x is KeysInLootLatePlugin);
        Assert.Contains(onLoads, x => x is KeysInLootDiagnosticPlugin);

        // Verify missing RagfairConfig fails DI activation of EconomyFeature instead of silently defaulting to null
        using ServiceProvider missingRagfairProvider = BuildDiProvider(env, includeRagfairConfig: false, includeSeasonalEventService: true);
        Assert.Throws<InvalidOperationException>(() => missingRagfairProvider.GetRequiredService<EconomyFeature>());

        // Verify missing SeasonalEventService fails DI activation of ContainerLootFeature instead of silently defaulting to null
        using ServiceProvider missingSeasonalProvider = BuildDiProvider(env, includeRagfairConfig: true, includeSeasonalEventService: false);
        Assert.Throws<InvalidOperationException>(() => missingSeasonalProvider.GetRequiredService<ContainerLootFeature>());

        // Verify missing QuestConfig fails DI activation of KeyCatalog instead of silently defaulting to null
        using ServiceProvider missingQuestCfgProvider = BuildDiProvider(
            env,
            includeRagfairConfig: true,
            includeSeasonalEventService: true,
            includeQuestConfig: false);
        Assert.Throws<InvalidOperationException>(() => missingQuestCfgProvider.GetRequiredService<IKeyCatalog>());

        // Verify missing LocationTable fails DI activation of SessionRouteTracker instead of silently defaulting to null
        using ServiceProvider missingLocationTableProvider = BuildDiProvider(
            env,
            includeRagfairConfig: true,
            includeSeasonalEventService: true,
            includeQuestConfig: true,
            includeLocationTable: false);
        Assert.Throws<InvalidOperationException>(() => missingLocationTableProvider.GetRequiredService<SessionRouteTracker>());

        // Verify every [Injectable] class in KeysInLoot.dll exposes a single public constructor with zero default parameters
        foreach (Type type in typeof(ModMetadata).Assembly.GetTypes())
        {
            if (type.GetCustomAttributes(inherit: false).Any(static a => a.GetType().Name.StartsWith("Injectable", StringComparison.Ordinal)))
            {
                ConstructorInfo publicCtor = Assert.Single(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
                Assert.All(
                    publicCtor.GetParameters(),
                    p => Assert.False(p.HasDefaultValue, $"[Injectable] '{type.Name}' parameter '{p.Name}' must not have a default value."));
            }
        }
    }

    private static ServiceProvider BuildDiProvider(
        InMemorySptEnvironment env,
        bool includeRagfairConfig,
        bool includeSeasonalEventService,
        bool includeQuestConfig = true,
        bool includeLocationTable = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(env.TemplateTable);
        if (includeLocationTable)
        {
            services.AddSingleton(env.LocationTable);
        }

        services.AddSingleton(env.ItemConfig);
        services.AddSingleton(env.TraderConfig);
        services.AddSingleton(env.LocationConfig);
        if (includeQuestConfig)
        {
            services.AddSingleton(env.QuestConfig);
        }

        if (includeRagfairConfig)
        {
            services.AddSingleton(env.RagfairConfig);
        }

        services.AddSingleton(new ItemFilterService(env.ItemConfig));
        services.AddSingleton(SptDatabaseLoader.CreateSptJsonUtil());
        services.AddSingleton((SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer)));
        services.AddSingleton((ProfileActivityService)RuntimeHelpers.GetUninitializedObject(typeof(ProfileActivityService)));

        if (includeSeasonalEventService)
        {
            services.AddSingleton(ContainerLootSimulator.CreateTestSeasonalEventService());
        }

        services.AddSingleton(TestLoggerProxy.Create<ConfigProvider>());
        services.AddSingleton(TestLoggerProxy.Create<BadLuckStateStore>());
        services.AddSingleton(TestLoggerProxy.Create<KeyCatalog>());
        services.AddSingleton(TestLoggerProxy.Create<SessionRouteTracker>());
        services.AddSingleton(TestLoggerProxy.Create<RaidSnapshotProvider>());
        services.AddSingleton(TestLoggerProxy.Create<EconomyFeature>());
        services.AddSingleton(TestLoggerProxy.Create<ContainerGridFeature>());
        services.AddSingleton(TestLoggerProxy.Create<ContainerLootFeature>());
        services.AddSingleton(TestLoggerProxy.Create<LooseLootFeature>());
        services.AddSingleton(TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
        services.AddSingleton(TestLoggerProxy.Create<KeysInLootLatePlugin>());
        services.AddSingleton(TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());
        services.AddSingleton(TestLoggerProxy.Create<RaidLootReceiptFeature>());

        var diHandler = new DependencyInjectionHandler(services);
        diHandler.AddInjectableTypesFromAssembly(typeof(ModMetadata).Assembly);
        diHandler.InjectAll();
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public void JsonSchemas_ShouldUsePureEcma262RegexesWithoutDotNetInlineFlags()
    {
        string schemasDir = System.IO.Path.Combine(AppContext.BaseDirectory, "schemas");
        string[] schemaFiles = Directory.GetFiles(schemasDir, "*.schema.json");
        Assert.Equal(2, schemaFiles.Length);

        var dotNetInlineFlagRegex = new Regex(@"\(\?[imsx-]+\)");
        foreach (string file in schemaFiles)
        {
            string text = File.ReadAllText(file, Encoding.UTF8);
            Assert.DoesNotMatch(dotNetInlineFlagRegex, text);
        }
    }

    [Fact]
    public void ConfigLoader_Load_ShouldWriteDefaultOnlyWhenMissing_LeaveInvalidOrWrongVersionFilesUntouched_AndWarnOnUnknownKeys()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_cfg_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");

            // 1. Missing config -> writes embedded v4 Balanced default
            ResolvedSettings freshResolved = ConfigLoader.Load(tempDir);
            Assert.True(File.Exists(configPath));
            Assert.Equal(PresetName.Balanced, freshResolved.Preset);
            Assert.True(freshResolved.Enabled);
            Assert.False(freshResolved.Economy.BanKeysFromFlea);
            Assert.False(freshResolved.Economy.BanKeysFromFence);

            // 1b. Explicit JSONC true round-trip binding for banKeysFromFlea & banKeysFromFence
            File.WriteAllText(
                configPath,
                """{ "configVersion": 4, "enabled": true, "preset": "Balanced", "banKeysFromFlea": true, "banKeysFromFence": true }""",
                Encoding.UTF8);
            ResolvedSettings explicitBans = ConfigLoader.Load(tempDir);
            Assert.True(explicitBans.Economy.BanKeysFromFlea);
            Assert.True(explicitBans.Economy.BanKeysFromFence);

            // 2. Non-v4 configVersion -> logs warning, returns Balanced defaults in memory, never rewrites disk or creates backup files
            string nonV4Text = "{ \"configVersion\": 3, \"preset\": \"Casual\", \"reduceCommonKeys\": true }";
            File.WriteAllText(configPath, nonV4Text, Encoding.UTF8);
            var (nonV4Logger, nonV4Recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings nonV4Resolved = ConfigLoader.Load(tempDir, nonV4Logger);
            Assert.Equal(PresetName.Balanced, nonV4Resolved.Preset);
            Assert.True(nonV4Resolved.Enabled);
            Assert.Equal(nonV4Text, File.ReadAllText(configPath, Encoding.UTF8));
            Assert.Single(Directory.GetFiles(tempDir));
            Assert.Contains(
                nonV4Recorder.Entries,
                e => e.Level == "Warning"
                     && e.Message.Contains("configVersion", StringComparison.Ordinal)
                     && e.Message.Contains("Delete or rename config.jsonc", StringComparison.Ordinal));

            // 3. [JsonExtensionData] logs warnings for unknown root & custom keys
            string unknownKeyJson = """
            {
              "configVersion": 4,
              "enabled": true,
              "preset": "Custom",
              "typoRootOption": 123,
              "custom": {
                "typoCustomOption": true
              }
            }
            """;
            File.WriteAllText(configPath, unknownKeyJson, Encoding.UTF8);
            var (logger, recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ConfigLoader.Load(tempDir, logger);

            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoRootOption", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoCustomOption", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_Resolve_ShouldAutoEnableOwnedDampeningOnExplicitSubOneMultiplier_AndSanitizeBounds()
    {
        // Hardcore defaults enableOwnedKeyDampening to false, unless user explicitly sets ownedKeyMultiplier < 1.0
        var hardcoreDefault = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Hardcore" });
        Assert.False(hardcoreDefault.SmartRules.EnableOwnedKeyDampening);
        Assert.Equal(1.0, hardcoreDefault.SmartRules.OwnedKeyMultiplier);

        var hardcoreWithOverride = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Hardcore",
            OwnedKeyMultiplier = 0.50
        });
        Assert.True(hardcoreWithOverride.SmartRules.EnableOwnedKeyDampening);
        Assert.Equal(0.50, hardcoreWithOverride.SmartRules.OwnedKeyMultiplier);

        var sanitized = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Custom",
            SpawnWeightMultiplier = double.NaN,
            MaxCombinedKeyMultiplier = 0.2,
            MaxLooseKeyProbability = 0.99,
            Custom = new CustomPresetConfig
            {
                MinCellsH = 0,
                MinCellsV = 99
            }
        });
        Assert.Equal(1.0, sanitized.SpawnWeightMultiplier);
        Assert.Equal(1.0, sanitized.MaxCombinedKeyMultiplier);
        Assert.Equal(0.95, sanitized.LooseLoot.MaxLooseKeyProbability);
        Assert.Equal(1, sanitized.Distribution.MinCellsH);
        Assert.Equal(14, sanitized.Distribution.MinCellsV);
    }

    [Fact]
    public void ConfigLoader_Resolve_ShouldWarnOnClampedValuesDecimalPercentTyposAndCustomSection3Overrides()
    {
        // 1. Default embedded config.jsonc and clean presets emit zero warnings
        foreach (string presetName in new[] { "Hardcore", "Balanced", "Casual", "Maniac" })
        {
            var (cleanLogger, cleanRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ConfigLoader.Resolve(new KeysInLootConfig { Preset = presetName }, cleanLogger);
            Assert.DoesNotContain(cleanRecorder.Entries, e => e.Level == "Warning");
        }

        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_clean_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var (defaultLogger, defaultRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ConfigLoader.Load(tempDir, defaultLogger);
            Assert.DoesNotContain(defaultRecorder.Entries, e => e.Level == "Warning");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        var (cleanCustomLogger, cleanCustomRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Custom",
                Custom = new CustomPresetConfig
                {
                    HomeMapBoostMultiplier = 2.0,
                    OwnedKeyMultiplier = 0.65,
                    MaxLooseKeyProbability = 0.15,
                    MinCellsH = 2,
                    MinCellsV = 2
                }
            },
            cleanCustomLogger);
        Assert.DoesNotContain(cleanCustomRecorder.Entries, e => e.Level == "Warning");

        // 2. Percentage typos (> 1.0) on decimal fields emit warnings with a decimal hint
        var (pctLogger, pctRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings pctResolved = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Balanced",
                MaxLooseKeyProbability = 15.0,
                OwnedKeyMultiplier = 65.0
            },
            pctLogger);
        Assert.Equal(0.95, pctResolved.LooseLoot.MaxLooseKeyProbability);
        Assert.Equal(1.0, pctResolved.SmartRules.OwnedKeyMultiplier);
        Assert.Contains(
            pctRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains("maxLooseKeyProbability", StringComparison.Ordinal)
                 && e.Message.Contains("0.95", StringComparison.Ordinal)
                 && e.Message.Contains("decimal", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            pctRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains("ownedKeyMultiplier", StringComparison.Ordinal)
                 && e.Message.Contains("1.0", StringComparison.Ordinal)
                 && e.Message.Contains("decimal", StringComparison.OrdinalIgnoreCase));

        // 3. Out-of-bounds values across root & custom fields emit warnings, and Custom warns on non-null Section 3 overrides
        var (boundsLogger, boundsRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings boundsResolved = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Custom",
                SpawnWeightMultiplier = -2.0,
                MaxCombinedKeyMultiplier = 0.5,
                HomeMapBoostMultiplier = 0.4,
                QuestKeyBoostMultiplier = 0.8,
                LooseKeyMultiplier = -1.0,
                MaxLooseKeyProbability = 0.001,
                Custom = new CustomPresetConfig
                {
                    OwnedKeyMultiplier = -0.25,
                    MinCellsH = 0,
                    MinCellsV = 20
                }
            },
            boundsLogger);
        Assert.Equal(0.0, boundsResolved.SpawnWeightMultiplier);
        Assert.Equal(1.0, boundsResolved.MaxCombinedKeyMultiplier);
        Assert.Equal(1.0, boundsResolved.SmartRules.HomeMapBoostMultiplier);
        Assert.Equal(1.0, boundsResolved.SmartRules.QuestKeyBoostMultiplier);
        Assert.Equal(0.0, boundsResolved.SmartRules.OwnedKeyMultiplier);
        Assert.Equal(0.0, boundsResolved.LooseLoot.LooseKeyMultiplier);
        Assert.Equal(0.01, boundsResolved.LooseLoot.MaxLooseKeyProbability);
        Assert.Equal(1, boundsResolved.Distribution.MinCellsH);
        Assert.Equal(14, boundsResolved.Distribution.MinCellsV);

        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("spawnWeightMultiplier", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("maxCombinedKeyMultiplier", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("homeMapBoostMultiplier", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("questKeyBoostMultiplier", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("custom.ownedKeyMultiplier", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("looseKeyMultiplier", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("maxLooseKeyProbability", StringComparison.Ordinal) && e.Message.Contains("0.01", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("custom.minCellsH", StringComparison.Ordinal));
        Assert.Contains(boundsRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("custom.minCellsV", StringComparison.Ordinal));
        Assert.Contains(
            boundsRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains("Preset is 'Custom'", StringComparison.Ordinal)
                 && e.Message.Contains("homeMapBoostMultiplier", StringComparison.Ordinal)
                 && e.Message.Contains("maxLooseKeyProbability", StringComparison.Ordinal));
    }

    [Fact]
    public void ConfigSchema_TestJson_ShouldAcceptPartialCustomNullsAndEnabledFalse_AndRejectInvalidPresetsOrUnknownFields()
    {
        string schemaPath = System.IO.Path.Combine(AppContext.BaseDirectory, "schemas", "config.schema.json");
        Assert.True(File.Exists(schemaPath));

        (string Name, string Json, bool ExpectedValid)[] cases =
        [
            (
                "PartialCustom",
                """{"configVersion":4,"enabled":true,"preset":"Custom","banKeysFromFlea":true,"banKeysFromFence":false,"custom":{"targetKeysPer100Containers":{"jacket":20.0},"levelCurve":{"fullLevel":18},"tierRatios":{"key":{"ultraRare":0.1}}}}""",
                true
            ),
            (
                "NullablesAndNestedNulls",
                """{"configVersion":4,"enabled":true,"preset":"Custom","mapMultipliers":null,"containerMultipliers":null,"custom":{"levelCurve":null,"targetKeysPer100Containers":{"jacket":null},"tierRatios":{"key":null,"safeKey":{"ultraRare":null}},"customContainerTargets":null}}""",
                true
            ),
            (
                "EnabledFalseWithNullCustom",
                """{"configVersion":4,"enabled":false,"preset":"Balanced","mapMultipliers":null,"containerMultipliers":null,"custom":null}""",
                true
            ),
            (
                "AcceptManiacPreset",
                """{"configVersion":4,"enabled":true,"preset":"Maniac"}""",
                true
            ),
            (
                "RejectDisabledPresetName",
                """{"configVersion":4,"enabled":true,"preset":"Disabled","mapMultipliers":null,"containerMultipliers":null,"custom":null}""",
                false
            ),
            (
                "RejectUnknownNestedTargetKey",
                """{"configVersion":4,"enabled":true,"preset":"Custom","custom":{"targetKeysPer100Containers":{"jackets":20.0}}}""",
                false
            ),
            (
                "RejectInvalidPreset",
                """{"configVersion":4,"enabled":true,"preset":"Ultra"}""",
                false
            ),
            (
                "RejectRemovedRootPriceMultiplier",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","fleaPriceMultiplier":1.0}""",
                false
            ),
            (
                "RejectRemovedCustomPriceMultiplier",
                """{"configVersion":4,"enabled":true,"preset":"Custom","custom":{"traderPriceMultiplier":1.0}}""",
                false
            ),
            (
                "AcceptPerKeyOverridesAndNullMultiplier",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","excludedKeys":["5780cf7f2459777de4559322","593962CA86F774068014D9AF"],"keyMultipliers":{"5780cfa52459777dfb276eb1":2.5,"5c94bbff86f7747ee735c08f":0.0,"5c1d0efb86f7744baf2e7b7b":1000.0,"5780cf942459777df90dcb72":null}}""",
                true
            ),
            (
                "AcceptNullPerKeyOverrideContainers",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","excludedKeys":null,"keyMultipliers":null}""",
                true
            ),
            (
                "RejectDuplicateExcludedKeys",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","excludedKeys":["5780cf7f2459777de4559322","5780cf7f2459777de4559322"]}""",
                false
            ),
            (
                "RejectMalformedExcludedKey",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","excludedKeys":["not-a-valid-mongoid"]}""",
                false
            ),
            (
                "RejectNullElementInExcludedKeys",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","excludedKeys":[null]}""",
                false
            ),
            (
                "RejectMalformedKeyMultiplierProperty",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","keyMultipliers":{"Dorm 314":2.0}}""",
                false
            ),
            (
                "RejectNegativeKeyMultiplier",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","keyMultipliers":{"5780cf7f2459777de4559322":-0.1}}""",
                false
            ),
            (
                "RejectAboveMaxKeyMultiplier",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","keyMultipliers":{"5780cf7f2459777de4559322":1000.1}}""",
                false
            ),
            (
                "AcceptWishlistKeyFocusOptions",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","enableWishlistKeyBoost":true,"wishlistKeyBoostMultiplier":2.5}""",
                true
            ),
            (
                "RejectBelowMinWishlistMultiplier",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","enableWishlistKeyBoost":true,"wishlistKeyBoostMultiplier":0.9}""",
                false
            ),
            (
                "RejectNullWishlistToggle",
                """{"configVersion":4,"enabled":true,"preset":"Balanced","enableWishlistKeyBoost":null}""",
                false
            ),
        ];

        AssertSchemaCases(schemaPath, cases);
    }

    [Fact]
    public void KeyCatalogSchema_TestJson_ShouldAcceptValidEntries_AndRejectDuplicatesOrInvalidEnums()
    {
        string schemaPath = System.IO.Path.Combine(AppContext.BaseDirectory, "schemas", "key_catalog.schema.json");
        Assert.True(File.Exists(schemaPath));

        (string Name, string Json, bool ExpectedValid)[] cases =
        [
            (
                "ValidEntry",
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"Dorm room 314 marked key","kind":"key","rarity":"ultraRare","isMapEntryKey":false,"exemptFromDampening":true,"homeMaps":["bigmap"],"questIds":["59674cd986f7744ab26e32f2"]}]}""",
                true
            ),
            (
                "RejectDuplicateHomeMaps",
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"DupHome","kind":"key","rarity":"rare","isMapEntryKey":false,"exemptFromDampening":false,"homeMaps":["bigmap","bigmap"],"questIds":[]}]}""",
                false
            ),
            (
                "RejectDuplicateQuestIds",
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"DupQuest","kind":"key","rarity":"rare","isMapEntryKey":false,"exemptFromDampening":false,"homeMaps":[],"questIds":["59674cd986f7744ab26e32f2","59674cd986f7744ab26e32f2"]}]}""",
                false
            ),
            (
                "RejectRemovedCappedLooseSpawnMaps",
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"RetiredCap","kind":"key","rarity":"rare","isMapEntryKey":false,"exemptFromDampening":false,"homeMaps":[],"questIds":[],"cappedLooseSpawnMaps":[]}]}""",
                false
            ),
            (
                "RejectInvalidRarity",
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"BadRarity","kind":"key","rarity":"legendary","isMapEntryKey":false,"exemptFromDampening":false,"homeMaps":[],"questIds":[]}]}""",
                false
            ),
            (
                "RejectInvalidMongoId",
                """{"schemaVersion":1,"keys":[{"id":"not-a-mongo-id","name":"BadId","kind":"key","rarity":"common","isMapEntryKey":false,"exemptFromDampening":false,"homeMaps":[],"questIds":[]}]}""",
                false
            ),
            (
                "RejectUnknownField",
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"ExtraField","kind":"key","rarity":"common","isMapEntryKey":false,"exemptFromDampening":false,"homeMaps":[],"questIds":[],"extra":true}]}""",
                false
            ),
        ];

        AssertSchemaCases(schemaPath, cases);
    }

    private static void AssertSchemaCases(string schemaPath, (string Name, string Json, bool ExpectedValid)[] cases)
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_schema_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var caseFiles = new List<(string Name, string FilePath, bool ExpectedValid)>(cases.Length);
            foreach (var (name, json, expected) in cases)
            {
                string fp = System.IO.Path.Combine(tempDir, $"{name}.json");
                File.WriteAllText(fp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                caseFiles.Add((name, fp, expected));
            }

            string scriptPath = System.IO.Path.Combine(tempDir, "validate.ps1");
            var sb = new StringBuilder();
            sb.AppendLine("param([string]$SchemaPath, [string]$Dir)");
            sb.AppendLine("Get-ChildItem -LiteralPath $Dir -Filter '*.json' | Sort-Object Name | ForEach-Object {");
            sb.AppendLine("    $raw = [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8)");
            sb.AppendLine("    $ok = Test-Json -Json $raw -SchemaFile $SchemaPath -ErrorAction SilentlyContinue");
            sb.AppendLine("    Write-Output \"$($_.BaseName)=$ok\"");
            sb.AppendLine("}");
            File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo("pwsh")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add(schemaPath);
            psi.ArgumentList.Add(tempDir);

            using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start pwsh.");
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert.True(proc.ExitCode == 0, $"pwsh Test-Json runner failed (exit {proc.ExitCode}): {stderr}");

            var results = stdout
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => bool.Parse(parts[1]), StringComparer.Ordinal);

            foreach (var (name, _, expected) in caseFiles)
            {
                Assert.True(results.ContainsKey(name), $"Missing Test-Json output for '{name}'. Output:\n{stdout}");
                Assert.True(expected == results[name], $"Schema case '{name}' expected valid={expected}, got {results[name]}.");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_Load_ShouldWarnOnNestedCustomTypos_AndFallBackInMemoryWithoutTouchingCorruptOrInvalidFiles()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_nested_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");

            // 1. Nested [JsonExtensionData] typos across all custom sub-objects + lowercase ItemCountWeight JSON binding
            string nestedTypoJson = """
            {
              "configVersion": 4,
              "enabled": true,
              "preset": "Custom",
              "custom": {
                "overrideLootDistribution": true,
                "jacketsItemCounts": [
                  { "count": 1, "relativeProbability": 700 },
                  { "count": 2, "relativeProbability": 300 }
                ],
                "levelCurve": { "fullLevel": 20, "typoCurveField": 99 },
                "targetKeysPer100Containers": { "jacket": 18.0, "jackets": 25.0 },
                "tierRatios": {
                  "typoTierGroup": {},
                  "key": { "superrare": 0.5 },
                  "keycard": { "typoKeycardRarity": 0.1 },
                  "safeKey": { "typoSafeKeyRarity": 0.2 },
                  "safeKeycard": { "typoSafeKeycardRarity": 0.3 }
                }
              }
            }
            """;
            File.WriteAllText(configPath, nestedTypoJson, Encoding.UTF8);
            var (logger, recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings resolved = ConfigLoader.Load(tempDir, logger);

            Assert.Equal(20, resolved.SmartRules.LevelCurve.FullLevel);
            Assert.Equal(18.0, resolved.TargetKeysPer100.Jacket);
            Assert.NotNull(resolved.Distribution.JacketsItemCounts);
            Assert.Equal(2, resolved.Distribution.JacketsItemCounts!.Count);
            Assert.Equal(700f, resolved.Distribution.JacketsItemCounts[0].RelativeProbability);

            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoCurveField", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("jackets", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoTierGroup", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("superrare", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoKeycardRarity", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoSafeKeyRarity", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoSafeKeycardRarity", StringComparison.Ordinal));

            // 2. Missing configVersion, malformed JSONC, literal null, and invalid field type all warn,
            //    fall back to Balanced in memory, leave config.jsonc untouched, and create zero backup files.
            string[] invalidFiles =
            [
                """{ "preset": "Casual" }""",
                "{ not valid jsonc",
                "null",
                """{ "configVersion": 4, "enabled": "not-a-boolean" }"""
            ];

            foreach (string rawInvalid in invalidFiles)
            {
                File.WriteAllText(configPath, rawInvalid, Encoding.UTF8);
                var (badLogger, badRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
                ResolvedSettings fallbackResolved = ConfigLoader.Load(tempDir, badLogger);
                Assert.Equal(PresetName.Balanced, fallbackResolved.Preset);
                Assert.True(fallbackResolved.Enabled);
                Assert.Equal(rawInvalid, File.ReadAllText(configPath, Encoding.UTF8));
                Assert.Single(Directory.GetFiles(tempDir));
                Assert.Contains(badRecorder.Entries, static e => e.Level == "Warning");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_Resolve_ShouldCanonicalizeEftMapIdsToFriendlySlugs_WithoutSupportingLegacySlugAliases()
    {
        var resolved = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            MapMultipliers = new Dictionary<string, double>
            {
                ["bigmap"] = 1.0,
                ["tarkovstreets"] = 1.4,
                ["rezervbase"] = 1.3,
                ["sandbox"] = 1.1,
                ["sandbox_high"] = 1.2,
                ["custom_mod_map"] = 1.7
            }
        });

        Assert.Equal(1.0, resolved.MapMultipliers["customs"]);
        Assert.False(resolved.MapMultipliers.ContainsKey("bigmap"));
        Assert.Equal(1.0, ContainerLootFeature.ResolveMapMultiplier("bigmap", resolved.MapMultipliers));
        Assert.Equal(1.0, ContainerLootFeature.ResolveMapMultiplier("customs", resolved.MapMultipliers));

        Assert.Equal(1.4, resolved.MapMultipliers["streets"]);
        Assert.False(resolved.MapMultipliers.ContainsKey("tarkovstreets"));
        Assert.Equal(1.4, ContainerLootFeature.ResolveMapMultiplier("tarkovstreets", resolved.MapMultipliers));

        Assert.Equal(1.3, resolved.MapMultipliers["reserve"]);
        Assert.False(resolved.MapMultipliers.ContainsKey("rezervbase"));
        Assert.Equal(1.3, ContainerLootFeature.ResolveMapMultiplier("rezervbase", resolved.MapMultipliers));

        Assert.Equal(1.1, resolved.MapMultipliers["ground_zero"]);
        Assert.False(resolved.MapMultipliers.ContainsKey("sandbox"));
        Assert.Equal(1.1, ContainerLootFeature.ResolveMapMultiplier("sandbox", resolved.MapMultipliers));

        Assert.Equal(1.2, resolved.MapMultipliers["ground_zero_high"]);
        Assert.Equal(1.7, resolved.MapMultipliers["custom_mod_map"]);

        // Unrecognized slug 'streets_of_tarkov' is NOT silently aliased to 'streets'
        var unknownStreetsSlug = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            MapMultipliers = new Dictionary<string, double>
            {
                ["streets_of_tarkov"] = 1.65
            }
        });
        Assert.True(unknownStreetsSlug.MapMultipliers.ContainsKey("streets_of_tarkov"));
        Assert.False(unknownStreetsSlug.MapMultipliers.ContainsKey("streets"));
        Assert.Equal(1.0, ContainerLootFeature.ResolveMapMultiplier("tarkovstreets", unknownStreetsSlug.MapMultipliers));
    }

    [Fact]
    public void KeyCatalog_ShouldFallbackToEmbedded_WarnOnTyposAndBadEnums_ExcludeOneRubAndGuardCycles()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_cat_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Embedded fallback when data/key_catalog.jsonc is absent on disk (zero warnings)
            var env1 = snapshot.CreateFreshEnvironment();
            var (logger1, recorder1) = TestLoggerProxy.CreateRecording<KeyCatalog>();
            var emptyDirConfig = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), tempDir);
            var catEmbedded = new KeyCatalog(emptyDirConfig, env1.TemplateTable, new ItemFilterService(env1.ItemConfig), logger1);
            catEmbedded.Hydrate();

            Assert.Equal(231, catEmbedded.Keys.Count);
            Assert.DoesNotContain(recorder1.Entries, e => e.Level == "Warning");

            // 2. Disk catalog with unknown root/entry fields and invalid kind/rarity logs warnings
            string dataDir = System.IO.Path.Combine(tempDir, "data");
            Directory.CreateDirectory(dataDir);
            string diskCatalogPath = System.IO.Path.Combine(dataDir, "key_catalog.jsonc");
            string badCatalogJson = """
            {
              "$schema": "../schemas/key_catalog.schema.json",
              "schemaVersion": 1,
              "typoCatalogRoot": 42,
              "keys": [
                {
                  "id": "5780cf7f2459777de4559322",
                  "name": "Dorm room 314 marked key",
                  "kind": "keyfob",
                  "rarity": "mythic",
                  "isMapEntryKey": false,
                  "exemptFromDampening": true,
                  "homeMaps": ["bigmap"],
                  "questIds": [],
                  "cappedLooseSpawnMaps": [],
                  "typoCatalogEntryField": "oops"
                }
              ]
            }
            """;
            File.WriteAllText(diskCatalogPath, badCatalogJson, Encoding.UTF8);

            var env2 = snapshot.CreateFreshEnvironment();
            var (logger2, recorder2) = TestLoggerProxy.CreateRecording<KeyCatalog>();
            var catTypo = new KeyCatalog(emptyDirConfig, env2.TemplateTable, new ItemFilterService(env2.ItemConfig), logger2);
            catTypo.Hydrate();

            Assert.Null(typeof(KeyDescriptor).GetProperty("CappedLooseSpawnMaps", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance));
            Assert.Contains(recorder2.Entries, e => e.Level == "Warning" && e.Message.Contains("typoCatalogRoot", StringComparison.Ordinal));
            Assert.Contains(recorder2.Entries, e => e.Level == "Warning" && e.Message.Contains("typoCatalogEntryField", StringComparison.Ordinal));
            Assert.Contains(recorder2.Entries, e => e.Level == "Warning" && e.Message.Contains("cappedLooseSpawnMaps", StringComparison.Ordinal));
            Assert.Contains(recorder2.Entries, e => e.Level == "Warning" && e.Message.Contains("keyfob", StringComparison.Ordinal));
            Assert.Contains(recorder2.Entries, e => e.Level == "Warning" && e.Message.Contains("mythic", StringComparison.Ordinal));

            // 2b. Corrupt & wrong-schemaVersion disk catalog -> warns and falls back to embedded 231-key catalog
            File.WriteAllText(diskCatalogPath, "{ malformed catalog", Encoding.UTF8);
            var (loggerCorrupt, recorderCorrupt) = TestLoggerProxy.CreateRecording<KeyCatalog>();
            var catCorrupt = new KeyCatalog(emptyDirConfig, env2.TemplateTable, new ItemFilterService(env2.ItemConfig), loggerCorrupt);
            catCorrupt.Hydrate();
            Assert.Equal(231, catCorrupt.Keys.Count);
            Assert.Equal(25, catCorrupt.Keys.Count(k => k.Rarity == KeyRarity.UltraRare));
            Assert.Contains(recorderCorrupt.Entries, e => e.Level == "Warning" && e.Message.Contains("Malformed", StringComparison.Ordinal));

            File.WriteAllText(diskCatalogPath, """{ "schemaVersion": 99, "keys": [] }""", Encoding.UTF8);
            var (loggerBadVer, recorderBadVer) = TestLoggerProxy.CreateRecording<KeyCatalog>();
            var catBadVer = new KeyCatalog(emptyDirConfig, env2.TemplateTable, new ItemFilterService(env2.ItemConfig), loggerBadVer);
            catBadVer.Hydrate();
            Assert.Equal(231, catBadVer.Keys.Count);
            Assert.Contains(recorderBadVer.Entries, e => e.Level == "Warning" && e.Message.Contains("schemaVersion 99", StringComparison.Ordinal));

            // 3. 1 RUB puzzle key exclusion + cyclic Parent guard (A -> B -> A, C -> C) + zero warnings on shipped catalog
            var env3 = snapshot.CreateFreshEnvironment();
            var puzzleKeyId = new MongoId("cccccccccccccccccccccccc");
            var cycleA = new MongoId("ddddddddddddddddddddddd1");
            var cycleB = new MongoId("ddddddddddddddddddddddd2");
            var selfCycle = new MongoId("ddddddddddddddddddddddd3");

            AddModdedKeyTemplate(env3.TemplateTable, puzzleKeyId, BalanceConstants.KeyMechanicalBaseclassId, "Common", hbPrice: 1.0, maxUses: 1);
            AddModdedKeyTemplate(env3.TemplateTable, cycleA, cycleB, "Rare", hbPrice: 50_000, maxUses: 10);
            AddModdedKeyTemplate(env3.TemplateTable, cycleB, cycleA, "Rare", hbPrice: 50_000, maxUses: 10);
            AddModdedKeyTemplate(env3.TemplateTable, selfCycle, selfCycle, "Rare", hbPrice: 50_000, maxUses: 10);

            var shippedDirConfig = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory);
            var (logger3, recorder3) = TestLoggerProxy.CreateRecording<KeyCatalog>();
            var catGuard = new KeyCatalog(shippedDirConfig, env3.TemplateTable, new ItemFilterService(env3.ItemConfig), logger3);
            catGuard.Hydrate();

            Assert.Equal(231, catGuard.Keys.Count);
            Assert.False(catGuard.ById.ContainsKey(puzzleKeyId));
            Assert.False(catGuard.ById.ContainsKey(cycleA));
            Assert.False(catGuard.ById.ContainsKey(cycleB));
            Assert.False(catGuard.ById.ContainsKey(selfCycle));
            Assert.DoesNotContain(recorder3.Entries, e => e.Level == "Warning");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task KeyCatalog_ShouldHydrate217Curated4TierKeys_RespectSvmDurability_AndClassifyModdedKeys()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");

        Assert.Equal(231, ctx.KeyCatalog.Keys.Count);
        Assert.Equal(52, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.Common));
        Assert.Equal(87, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.Rare));
        Assert.Equal(67, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.SuperRare));
        Assert.Equal(25, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.UltraRare));
        Assert.Equal(49, ctx.KeyCatalog.Keys.Count(k => k.ExemptFromDampening));

        // Saving the Mole (TerraGroup science office key) -> Common + Sandbox / Sandbox_high
        var moleKeyId = new MongoId("658199aa38c79576a2569e13");
        Assert.True(ctx.KeyCatalog.ById.TryGetValue(moleKeyId, out var moleKey));
        Assert.Equal(KeyRarity.Common, moleKey!.Rarity);
        Assert.Contains("Sandbox", (IEnumerable<string>)moleKey.HomeMaps);
        Assert.Contains("Sandbox_high", (IEnumerable<string>)moleKey.HomeMaps);

        // Verify zero QuestItem, Node, blacklisted, or <= 1 RUB items
        var itemFilter = new ItemFilterService(ctx.Environment.ItemConfig);
        foreach (var kd in ctx.KeyCatalog.Keys)
        {
            TemplateItem tpl = ctx.Environment.TemplateTable.Items[kd.Id];
            Assert.False(tpl.Properties?.QuestItem == true);
            Assert.NotEqual("Node", tpl.Type, StringComparer.OrdinalIgnoreCase);
            Assert.False(itemFilter.IsItemBlacklisted(kd.Id));
            Assert.False(itemFilter.IsLootableItemBlacklisted(kd.Id));
        }

        // Verify live SVM MaximumNumberOfUsage inheritance + uncurated modded key fallback (<600k vs >=600k UltraRare)
        var env2 = snapshot.CreateFreshEnvironment();
        var dorm314 = new MongoId("5780cf7f2459777de4559322");
        env2.TemplateTable.Items[dorm314].Properties!.MaximumNumberOfUsage = 120;

        var moddedRareId = new MongoId("aaaaaaaaaaaaaaaaaaaaaaaa");
        var moddedUltraRareId = new MongoId("bbbbbbbbbbbbbbbbbbbbbbbb");
        AddModdedKeyTemplate(env2.TemplateTable, moddedRareId, BalanceConstants.KeyMechanicalBaseclassId, "Rare", hbPrice: 120_000, maxUses: 25);
        AddModdedKeyTemplate(env2.TemplateTable, moddedUltraRareId, BalanceConstants.KeycardBaseclassId, "Superrare", hbPrice: 750_000, maxUses: 8);

        var cfg = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory);
        var cat2 = new KeyCatalog(cfg, env2.TemplateTable, new ItemFilterService(env2.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        cat2.Hydrate();

        Assert.Equal(233, cat2.Keys.Count);
        Assert.Equal(120, cat2.ById[dorm314].MaxUses);

        Assert.False(cat2.ById[moddedRareId].IsCurated);
        Assert.Equal(KeyKind.Key, cat2.ById[moddedRareId].Kind);
        Assert.Equal(KeyRarity.Rare, cat2.ById[moddedRareId].Rarity);

        Assert.False(cat2.ById[moddedUltraRareId].IsCurated);
        Assert.Equal(KeyKind.Keycard, cat2.ById[moddedUltraRareId].Kind);
        Assert.Equal(KeyRarity.UltraRare, cat2.ById[moddedUltraRareId].Rarity);
        Assert.Equal(8, cat2.ById[moddedUltraRareId].MaxUses);
    }

    [Fact]
    public void KeyCatalog_HomeMaps_ShouldUseValidMapIds_AndMatchVerifiedDoorUnlockLocations()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();
        var cfg = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory);
        var (logger, recorder) = TestLoggerProxy.CreateRecording<KeyCatalog>();
        var catalog = new KeyCatalog(cfg, env.TemplateTable, new ItemFilterService(env.ItemConfig), logger);
        catalog.Hydrate();

        Assert.Equal(231, catalog.Keys.Count);
        Assert.DoesNotContain(recorder.Entries, e => e.Level == "Warning");

        // Every homeMap slug across all 231 keys must match a known EFT location ID
        foreach (KeyDescriptor key in catalog.Keys)
        {
            foreach (string mapSlug in key.HomeMaps)
            {
                Assert.True(
                    BalanceConstants.MapIdToFriendlySlug.ContainsKey(mapSlug),
                    $"Catalog key '{key.Name}' ({key.Id}) references unknown homeMap '{mapSlug}'.");
            }

            if (key.IsMapEntryKey)
            {
                Assert.Empty(key.HomeMaps);
            }
        }

        // Verified door/container unlock map invariants
        (string Id, string[] ExpectedMaps)[] expectedMappings =
        [
            ("63a3a93f8a56922e82001f5d", ["TarkovStreets"]),                             // Abandoned factory marked key
            ("61a6446f4b5f8b70f451b166", ["Lighthouse"]),                                // Cold storage room key
            ("5448ba0b4bdc2d02308b456c", ["factory4_day", "factory4_night", "bigmap"]),  // Factory emergency exit key
            ("59136f6f86f774447a1ed173", []),                                            // Folding car key
            ("5a0f045e86f7745b0f0d0e42", ["Shoreline"]),                                 // Gas station safe key
            ("5d8e15b686f774445103b190", ["Shoreline"]),                                 // HEP station storage room key
            ("67c031b79320f644db06f456", ["bigmap", "laboratory", "RezervBase", "TarkovStreets"]), // Blank RFID keycard
            ("69bb3f278af9f360ee010a7a", ["Icebreaker"]),                                // Compartment C-1 keycard
            ("62987dfc402c7f69bf010923", ["Lighthouse"]),                                // Substation marked key
            ("5ad5d64486f774079b080af8", ["Interchange"]),                               // NecrusPharm pharmacy key
            ("5e42c81886f7742a01529f57", ["Interchange"]),                               // Object #11SR keycard
            ("5e42c83786f7742a021fdf3c", ["Interchange"]),                               // Object #21WS keycard
            ("61aa5aed32a4743c3453d319", ["Lighthouse"]),                                // Police truck cabin key
            ("62987c658081af308d7558c6", ["Lighthouse"]),                                // Radar station commandant room key
            ("5a0eb38b86f774153b320eb0", ["Shoreline"]),                                 // SMW car key
            ("5c1f79a086f7746ed066fb8f", ["laboratory"]),                                // TerraGroup Labs arsenal storage room key
            ("5c1e2a1e86f77431ea0ea84c", ["laboratory"]),                                // TerraGroup Labs manager's office room key
            ("5c1e2d1f86f77431e9280bee", ["laboratory"]),                                // TerraGroup Labs weapon testing area key
            ("66acd6702b17692df20144c0", ["factory4_day", "factory4_night"]),            // TerraGroup storage room keycard
            ("61aa5b7db225ac1ead7957c1", ["Lighthouse"]),                                // USEC cottage first safe key
            ("66265d7be65f224b2e17c6aa", ["Lighthouse"]),                                // USEC cottage room key
            ("61aa5ba8018e9821b7368da9", ["Lighthouse"]),                                // USEC cottage second safe key
            ("6581998038c79576a2569e11", ["Sandbox", "Sandbox_high"]),                   // Unity Credit Bank cash register key
            ("5913651986f774432f15d132", []),                                            // VAZ car key
            ("59148f8286f7741b951ea113", []),                                            // Weapon safe key
            ("591ae8f986f77406f854be45", []),                                            // Yotota car key
        ];

        foreach (var (idStr, expectedMaps) in expectedMappings)
        {
            var id = new MongoId(idStr);
            Assert.True(catalog.ById.TryGetValue(id, out KeyDescriptor? key), $"Missing key '{idStr}' in catalog.");
            Assert.Equal(
                expectedMaps.OrderBy(static m => m, StringComparer.OrdinalIgnoreCase),
                key!.HomeMaps.OrderBy(static m => m, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ConfigLoader_Load_ShouldRejectFutureVersionsWithoutRewriting_WarnBuiltInTargetsAndItemCountTypos_AndOmitLegacyShims()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_w14_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");

            // 1. configVersion > 4 logs warning, falls back to Balanced in memory, and leaves config.jsonc untouched (zero backups)
            string v5Raw = """{ "configVersion": 5, "enabled": false, "preset": "Hardcore" }""";
            File.WriteAllText(configPath, v5Raw, Encoding.UTF8);
            var (v5Logger, v5Recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings v5Fallback = ConfigLoader.Load(tempDir, v5Logger);
            Assert.True(v5Fallback.Enabled);
            Assert.Equal(PresetName.Balanced, v5Fallback.Preset);
            Assert.Equal(v5Raw, File.ReadAllText(configPath, Encoding.UTF8));
            Assert.Single(Directory.GetFiles(tempDir));
            Assert.Contains(v5Recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("configVersion", StringComparison.Ordinal));

            // 2. Valid v4 with enabled: false disables cleanly without modifying disk
            string v4DisabledRaw = """{ "configVersion": 4, "enabled": false, "preset": "Hardcore" }""";
            File.WriteAllText(configPath, v4DisabledRaw, Encoding.UTF8);
            ResolvedSettings v4Disabled = ConfigLoader.Load(tempDir);
            Assert.False(v4Disabled.Enabled);
            Assert.Equal(PresetName.Hardcore, v4Disabled.Preset);
            Assert.Equal(v4DisabledRaw, File.ReadAllText(configPath, Encoding.UTF8));

            // 3. Built-in container ID in custom.customContainerTargets logs warning & is ignored; non-built-in ID accepted
            //    and ItemCountWeight unknown JSON properties log [JsonExtensionData] warnings.
            string customTypoJson = $$"""
            {
              "configVersion": 4,
              "enabled": true,
              "preset": "Custom",
              "custom": {
                "overrideLootDistribution": true,
                "jacketsItemCounts": [
                  { "count": 1, "relativeProbability": 700, "typoJacketCountField": 123 }
                ],
                "duffleBagsItemCounts": [
                  { "count": 2, "relativeProbability": 100, "typoDuffleCountField": true }
                ],
                "deadScavsItemCounts": [
                  { "count": 1, "relativeProbability": 100, "typoDeadScavCountField": "bad" }
                ],
                "customContainerTargets": {
                  "{{BalanceConstants.StandardJacketTemplateId}}": 20.0,
                  "{{BalanceConstants.ExcludedCashOnlyTellerSafeBankId}}": 7.5
                }
              }
            }
            """;
            File.WriteAllText(configPath, customTypoJson, Encoding.UTF8);
            var (customLogger, customRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings customResolved = ConfigLoader.Load(tempDir, customLogger);

            Assert.False(customResolved.CustomContainerTargets.ContainsKey(BalanceConstants.StandardJacketTemplateId));
            Assert.Equal(7.5, customResolved.CustomContainerTargets[BalanceConstants.ExcludedCashOnlyTellerSafeBankId]);
            Assert.Contains(customRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains(BalanceConstants.StandardJacketTemplateId.ToString(), StringComparison.Ordinal));
            Assert.Contains(customRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoJacketCountField", StringComparison.Ordinal));
            Assert.Contains(customRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoDuffleCountField", StringComparison.Ordinal));
            Assert.Contains(customRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoDeadScavCountField", StringComparison.Ordinal));

            // 4. Retired constants and legacy migration/alias members are absent
            const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            Assert.Null(typeof(BalanceConstants).GetField("MongoIdHexLength", AnyStatic));
            Assert.Null(typeof(BalanceConstants).GetField("MinimumUsedKeyPriceFactor", AnyStatic));
            Assert.Null(typeof(BalanceConstants).GetField("LegacyMapSlugAliases", AnyStatic));
            Assert.Null(typeof(ConfigLoader).GetMethod("LoadOrMigrate", AnyStatic));
            Assert.Null(typeof(ConfigLoader).GetMethod("ApplyDisabledFlagToTemplate", AnyStatic));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_And_TemplateTraversal_ShouldRejectDisabledPresetAlias_ClampBounds_AndGuardCycles()
    {
        // 1. "Disabled" preset name is not supported: logs unknown-preset warning, falls back to Balanced, and leaves Enabled == true
        var (disabledAliasLogger, disabledAliasRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings disabledAliasResolved = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Enabled = true,
                Preset = "Disabled"
            },
            disabledAliasLogger);
        Assert.True(disabledAliasResolved.Enabled);
        Assert.Equal(PresetName.Balanced, disabledAliasResolved.Preset);
        Assert.Contains(disabledAliasRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("Disabled", StringComparison.Ordinal));

        // 2. Unknown preset, unrecognized containerMultipliers key, malformed customContainerTargets MongoId,
        //    inverted levelCurve clamping, and SanitizeItemCounts NaN/negative/zero handling
        var (logger, recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings edgeSettings = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "UnknownPresetName",
                ContainerMultipliers = new Dictionary<string, double>
                {
                    ["stash"] = 2.0,
                    ["jacket"] = 1.5
                }
            },
            logger);
        Assert.Equal(PresetName.Balanced, edgeSettings.Preset);
        Assert.Equal(1.5, edgeSettings.ContainerMultipliers[ContainerFamily.Jacket]);
        Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("UnknownPresetName", StringComparison.Ordinal));
        Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("stash", StringComparison.Ordinal));

        var (customLogger, customRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings customEdge = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Custom",
                Custom = new CustomPresetConfig
                {
                    OverrideLootDistribution = true,
                    LevelCurve = new LevelCurveDto { MinLevel = 30, FullLevel = 10, MaxLevel = 20 },
                    JacketsItemCounts =
                    [
                        new ItemCountWeight(-3, 50f),
                        new ItemCountWeight(1, float.NaN),
                        new ItemCountWeight(2, float.PositiveInfinity),
                        new ItemCountWeight(3, -10f),
                    ],
                    DuffleBagsItemCounts =
                    [
                        new ItemCountWeight(1, 0f),
                    ],
                    CustomContainerTargets = new Dictionary<string, double>
                    {
                        ["not-a-valid-mongoid"] = 5.0
                    }
                }
            },
            customLogger);

        Assert.Equal(30, customEdge.SmartRules.LevelCurve.MinLevel);
        Assert.Equal(30, customEdge.SmartRules.LevelCurve.FullLevel);
        Assert.Equal(30, customEdge.SmartRules.LevelCurve.MaxLevel);
        Assert.NotNull(customEdge.Distribution.JacketsItemCounts);
        Assert.Single(customEdge.Distribution.JacketsItemCounts!);
        Assert.Equal(0, customEdge.Distribution.JacketsItemCounts![0].Count);
        Assert.Null(customEdge.Distribution.DuffleBagsItemCounts);
        Assert.Contains(customRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("not-a-valid-mongoid", StringComparison.Ordinal));

        // 3. TemplateTraversal.TryResolveKeyKind cycle and MaxTemplateParentTraversalDepth (32 hops) cutoff
        var items = new Dictionary<MongoId, TemplateItem>();
        static TemplateItem MakeParentTpl(MongoId id, MongoId parent)
        {
            var t = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
            typeof(TemplateItem).GetProperty("Id")!.SetValue(t, id);
            typeof(TemplateItem).GetProperty("Parent")!.SetValue(t, parent);
            typeof(TemplateItem).GetProperty("Type")!.SetValue(t, "Item");
            return t;
        }

        var cycA = new MongoId("aaaaaaaaaaaaaaaaaaaaaaaa");
        var cycB = new MongoId("bbbbbbbbbbbbbbbbbbbbbbbb");
        items[cycA] = MakeParentTpl(cycA, cycB);
        items[cycB] = MakeParentTpl(cycB, cycA);
        Assert.False(TemplateTraversal.TryResolveKeyKind(cycA, items, out _));

        // Build a 34-hop chain above leaf -> exceeds MaxTemplateParentTraversalDepth (32), so TryResolveKeyKind returns false
        MongoId currentParent = BalanceConstants.KeyRootBaseclassId;
        items[currentParent] = MakeParentTpl(currentParent, default);
        MongoId deepLeaf = default;
        for (int depth = 1; depth <= 34; depth++)
        {
            var nextId = new MongoId($"{depth:x24}");
            items[nextId] = MakeParentTpl(nextId, currentParent);
            currentParent = nextId;
            deepLeaf = nextId;
        }

        Assert.False(TemplateTraversal.TryResolveKeyKind(deepLeaf, items, out _));
    }

    [Fact]
    public void ManiacPreset_ShouldResolveExactSafeClassic170TributeSettings_AutoEnableOwnedDampeningOnExplicitOverride_AndSyncBugReportTemplate()
    {
        Assert.Equal(0.95, BalanceConstants.MaxContainerPerSlotKeyShare);
        Assert.Equal(3, BalanceConstants.ManiacJacketGridCells);
        Assert.True(Enum.TryParse<PresetName>("Maniac", ignoreCase: false, out PresetName maniacEnum));
        Assert.Equal(PresetName.Maniac, maniacEnum);
        Assert.Same(BalanceConstants.ManiacPreset, BalanceConstants.GetPresetDefinition(PresetName.Maniac));

        var (logger, recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings maniac = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Maniac" }, logger);
        ResolvedSettings maniacTrimmed = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "  maniac " }, logger);

        Assert.Empty(recorder.Entries);
        Assert.Equal(maniacEnum, maniac.Preset);
        Assert.Equal(maniacEnum, maniacTrimmed.Preset);
        Assert.Equal(maniac.Distribution, maniacTrimmed.Distribution);
        Assert.Equal(maniac.SmartRules, maniacTrimmed.SmartRules);
        Assert.Equal(maniac.LooseLoot, maniacTrimmed.LooseLoot);
        Assert.Equal(maniac.TargetKeysPer100, maniacTrimmed.TargetKeysPer100);
        Assert.Equal(maniac.TierRatios, maniacTrimmed.TierRatios);

        // Distribution: 3x3 Jacket floor, additive 0-empty rolls, non-Custom eCal == ePost
        Assert.True(maniac.Distribution.OverrideLootDistribution);
        Assert.Equal(3, maniac.Distribution.MinCellsH);
        Assert.Equal(3, maniac.Distribution.MinCellsV);
        Assert.False(maniac.Distribution.HasUserCustomItemCountOverride);
        Assert.Equal(
            [(1, 200f), (2, 500f), (3, 250f), (4, 50f)],
            maniac.Distribution.JacketsItemCounts!.Select(static x => (x.Count, x.RelativeProbability)));
        Assert.Equal(
            [(1, 150f), (2, 350f), (3, 350f), (4, 150f)],
            maniac.Distribution.DuffleBagsItemCounts!.Select(static x => (x.Count, x.RelativeProbability)));
        Assert.Equal(
            [(3, 100f), (4, 220f), (5, 300f), (6, 220f), (7, 110f), (8, 50f)],
            maniac.Distribution.DeadScavsItemCounts!.Select(static x => (x.Count, x.RelativeProbability)));

        // Container targets & tier ratios
        Assert.Equal(new TargetKeysPer100Settings(118.0, 63.0, 93.0, 5.5, 8.0), maniac.TargetKeysPer100);
        Assert.Equal(new RarityWeightsSettings(1.0, 1.0, 0.90, 0.75, 0.50), maniac.TierRatios.Key);
        Assert.Equal(new RarityWeightsSettings(0.85, 0.85, 0.85, 0.85, 0.60), maniac.TierRatios.Keycard);
        Assert.Equal(new RarityWeightsSettings(0.0, 0.0, 0.85, 0.75, 0.55), maniac.TierRatios.SafeKey);
        Assert.Equal(new RarityWeightsSettings(0.0, 0.0, 0.85, 0.85, 0.65), maniac.TierRatios.SafeKeycard);

        // Unthrottled SmartRules + gentle map/quest helpers + Casual-parity loose world spawns + untouched economy
        Assert.False(maniac.SmartRules.EnableLevelScaling);
        Assert.Equal(new LevelCurveSettings(1, 10, 25, 1.0, 1.0, 1.0, 1.0, 1.0), maniac.SmartRules.LevelCurve);
        Assert.True(maniac.SmartRules.EnableHomeMapBoost);
        Assert.Equal(1.6, maniac.SmartRules.HomeMapBoostMultiplier);
        Assert.False(maniac.SmartRules.EnableOwnedKeyDampening);
        Assert.Equal(1.0, maniac.SmartRules.OwnedKeyMultiplier);
        Assert.True(maniac.SmartRules.ExemptKeycardsAndLimitedKeys);
        Assert.True(maniac.SmartRules.EnableQuestKeyBoost);
        Assert.Equal(3.0, maniac.SmartRules.QuestKeyBoostMultiplier);

        Assert.True(maniac.LooseLoot.EnableLooseKeyBoost);
        Assert.Equal(8.0, maniac.LooseLoot.LooseKeyMultiplier);
        Assert.Equal(0.25, maniac.LooseLoot.MaxLooseKeyProbability);
        Assert.False(maniac.Economy.BanKeysFromFlea);
        Assert.False(maniac.Economy.BanKeysFromFence);

        // Section 3 ownedKeyMultiplier < 1.0 auto-enables dampening on Maniac just like Hardcore
        ResolvedSettings maniacWithDampening = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Maniac",
            OwnedKeyMultiplier = 0.50
        });
        Assert.True(maniacWithDampening.SmartRules.EnableOwnedKeyDampening);
        Assert.Equal(0.50, maniacWithDampening.SmartRules.OwnedKeyMultiplier);

        // Verify .github/ISSUE_TEMPLATE/bug_report.yml includes Maniac in the preset dropdown
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(System.IO.Path.Combine(dir.FullName, "release.ps1")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        string bugReportPath = System.IO.Path.Combine(dir!.FullName, ".github", "ISSUE_TEMPLATE", "bug_report.yml");
        Assert.True(File.Exists(bugReportPath));
        string bugReportText = File.ReadAllText(bugReportPath, Encoding.UTF8);
        Assert.Contains("- Maniac", bugReportText, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigLoader_Load_ShouldMergeConfigUserJsoncAtJsonDomLayer_PreservingBaseValuesAndResettingNullableOverrides()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_user_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");
            string userConfigPath = System.IO.Path.Combine(tempDir, "config.user.jsonc");

            // 1. DOM merge preserves omitted non-nullable base values, resets explicit null Section 3 fields,
            //    and merges nested mapMultipliers / containerMultipliers dictionaries recursively.
            File.WriteAllText(
                configPath,
                """
                {
                  "configVersion": 4,
                  "enabled": true,
                  "preset": "Casual",
                  "spawnWeightMultiplier": 1.7,
                  "banKeysFromFlea": true,
                  "banKeysFromFence": false,
                  "protectCappedWorldKeySpawns": false,
                  "debugLogs": true,
                  "enableOwnedKeyDampening": false,
                  "homeMapBoostMultiplier": 2.5,
                  "mapMultipliers": {
                    "customs": 1.20,
                    "laboratory": 1.25
                  },
                  "containerMultipliers": {
                    "jacket": 1.4
                  }
                }
                """,
                Encoding.UTF8);

            File.WriteAllText(
                userConfigPath,
                """
                {
                  // User overrides with comments and trailing commas; configVersion omitted intentionally.
                  /* Switch preset and reset Section 3 fields back to preset defaults. */
                  "preset": "Hardcore",
                  "banKeysFromFence": true,
                  "enableOwnedKeyDampening": null,
                  "homeMapBoostMultiplier": null,
                  "mapMultipliers": {
                    "woods": 1.5,
                    "Customs": 1.0,
                  },
                  "containerMultipliers": {
                    "safe": 2.0,
                  },
                }
                """,
                Encoding.UTF8);

            var (logger, recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings merged = ConfigLoader.Load(tempDir, logger);

            Assert.True(merged.Enabled);
            Assert.Equal(PresetName.Hardcore, merged.Preset);
            Assert.Equal(1.7, merged.SpawnWeightMultiplier);
            Assert.True(merged.Economy.BanKeysFromFlea);
            Assert.True(merged.Economy.BanKeysFromFence);
            Assert.False(merged.ProtectCappedWorldKeySpawns);
            Assert.True(merged.DebugLogs);
            Assert.False(merged.SmartRules.EnableOwnedKeyDampening);
            Assert.Equal(2.2, merged.SmartRules.HomeMapBoostMultiplier);
            Assert.Equal(1.0, merged.MapMultipliers["customs"]);
            Assert.Equal(1.25, merged.MapMultipliers["laboratory"]);
            Assert.Equal(1.25, merged.MapMultipliers["labyrinth"]);
            Assert.Equal(1.5, merged.MapMultipliers["woods"]);
            Assert.Equal(1.4, merged.ContainerMultipliers[ContainerFamily.Jacket]);
            Assert.Equal(2.0, merged.ContainerMultipliers[ContainerFamily.Safe]);
            Assert.Contains(recorder.Entries, static e => e.Level == "Info" && e.Message.Contains("config.user.jsonc", StringComparison.Ordinal));
            Assert.DoesNotContain(recorder.Entries, static e => e.Level is "Warning" or "Error");

            // 2. Deep recursive merge inside custom.*, wholesale array replacement, and preserved Section 3 warning.
            File.WriteAllText(
                configPath,
                """
                {
                  "configVersion": 4,
                  "enabled": true,
                  "preset": "Balanced",
                  "homeMapBoostMultiplier": 2.4,
                  "custom": {
                    "overrideLootDistribution": true,
                    "levelCurve": {
                      "minLevel": 1,
                      "fullLevel": 22,
                      "maxLevel": 42
                    },
                    "jacketsItemCounts": [
                      { "count": 1, "relativeProbability": 500 },
                      { "count": 2, "relativeProbability": 500 }
                    ]
                  }
                }
                """,
                Encoding.UTF8);

            File.WriteAllText(
                userConfigPath,
                """
                {
                  "configVersion": 4,
                  "preset": "Custom",
                  "custom": {
                    "levelCurve": {
                      "fullLevel": 18
                    },
                    "jacketsItemCounts": [
                      { "count": 3, "relativeProbability": 100 }
                    ]
                  }
                }
                """,
                Encoding.UTF8);

            var (customLogger, customRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings customMerged = ConfigLoader.Load(tempDir, customLogger);

            Assert.Equal(PresetName.Custom, customMerged.Preset);
            Assert.Equal(1, customMerged.SmartRules.LevelCurve.MinLevel);
            Assert.Equal(18, customMerged.SmartRules.LevelCurve.FullLevel);
            Assert.Equal(42, customMerged.SmartRules.LevelCurve.MaxLevel);
            Assert.NotNull(customMerged.Distribution.JacketsItemCounts);
            Assert.Single(customMerged.Distribution.JacketsItemCounts!);
            Assert.Equal(3, customMerged.Distribution.JacketsItemCounts![0].Count);
            Assert.Equal(2.4, customMerged.SmartRules.HomeMapBoostMultiplier);
            Assert.Contains(
                customRecorder.Entries,
                static e => e.Level == "Warning" && e.Message.Contains("homeMapBoostMultiplier", StringComparison.Ordinal));

            // 3. Missing config.jsonc regenerates default file AND still applies existing config.user.jsonc on first boot.
            File.Delete(configPath);
            File.WriteAllText(
                userConfigPath,
                """{ "preset": "Maniac", "banKeysFromFlea": true }""",
                Encoding.UTF8);

            var (regenLogger, regenRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings regenMerged = ConfigLoader.Load(tempDir, regenLogger);

            Assert.True(File.Exists(configPath));
            Assert.Equal(PresetName.Maniac, regenMerged.Preset);
            Assert.True(regenMerged.Economy.BanKeysFromFlea);
            Assert.Contains(regenRecorder.Entries, static e => e.Level == "Info" && e.Message.Contains("config.user.jsonc", StringComparison.Ordinal));
            Assert.DoesNotContain(regenRecorder.Entries, static e => e.Level is "Warning" or "Error");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_Load_ShouldFallbackToBaseConfigAndLeaveFilesUntouched_WhenConfigUserJsoncIsInvalid()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_user_bad_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");
            string userConfigPath = System.IO.Path.Combine(tempDir, "config.user.jsonc");

            const string validBase = """
                {
                  "configVersion": 4,
                  "enabled": true,
                  "preset": "Casual",
                  "spawnWeightMultiplier": 1.8,
                  "banKeysFromFlea": true
                }
                """;
            File.WriteAllText(configPath, validBase, Encoding.UTF8);

            string[] invalidOverlays =
            [
                "{ not valid jsonc",
                "null",
                "[1, 2, 3]",
                """{ "configVersion": 3, "preset": "Hardcore" }""",
                """{ "configVersion": 5, "preset": "Hardcore" }""",
                """{ "configVersion": "4", "preset": "Hardcore" }""",
                """{ "configVersion": null, "preset": "Hardcore" }""",
                """{ "enabled": "yes" }""",
                """{ "spawnWeightMultiplier": null }""",
                """{ "mapMultipliers": { "customs": null } }"""
            ];

            foreach (string rawInvalid in invalidOverlays)
            {
                File.WriteAllText(userConfigPath, rawInvalid, Encoding.UTF8);
                var (badLogger, badRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();

                ResolvedSettings resolved = ConfigLoader.Load(tempDir, badLogger);

                Assert.Equal(PresetName.Casual, resolved.Preset);
                Assert.Equal(1.8, resolved.SpawnWeightMultiplier);
                Assert.True(resolved.Economy.BanKeysFromFlea);
                Assert.Equal(validBase, File.ReadAllText(configPath, Encoding.UTF8));
                Assert.Equal(rawInvalid, File.ReadAllText(userConfigPath, Encoding.UTF8));
                Assert.Equal(2, Directory.GetFiles(tempDir).Length);
                Assert.Contains(
                    badRecorder.Entries,
                    static e => e.Level == "Warning" && e.Message.Contains("config.user.jsonc", StringComparison.Ordinal));
            }

            // Unknown key typo inside config.user.jsonc warns while applying valid settings.
            File.WriteAllText(
                userConfigPath,
                """{ "preset": "Hardcore", "typoUserSetting": 123 }""",
                Encoding.UTF8);
            var (typoLogger, typoRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings withTypo = ConfigLoader.Load(tempDir, typoLogger);
            Assert.Equal(PresetName.Hardcore, withTypo.Preset);
            Assert.Contains(
                typoRecorder.Entries,
                static e => e.Level == "Warning" && e.Message.Contains("typoUserSetting", StringComparison.Ordinal));

            // Broken base config.jsonc + valid config.user.jsonc warns about config.jsonc, leaves it untouched,
            // and applies config.user.jsonc over the embedded Balanced base.
            const string brokenBase = "{ malformed base";
            File.WriteAllText(configPath, brokenBase, Encoding.UTF8);
            File.WriteAllText(userConfigPath, """{ "preset": "Hardcore", "banKeysFromFence": true }""", Encoding.UTF8);

            var (brokenBaseLogger, brokenBaseRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings recovered = ConfigLoader.Load(tempDir, brokenBaseLogger);

            Assert.Equal(PresetName.Hardcore, recovered.Preset);
            Assert.True(recovered.Economy.BanKeysFromFence);
            Assert.False(recovered.Economy.BanKeysFromFlea);
            Assert.Equal(brokenBase, File.ReadAllText(configPath, Encoding.UTF8));
            Assert.Contains(
                brokenBaseRecorder.Entries,
                static e => e.Level == "Warning" && e.Message.Contains("config.jsonc", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_PerKeyOverrides_ShouldCanonicalizeClampWarnOnceAndSupportConfigUserNullClearing()
    {
        Assert.Equal(1000.0, BalanceConstants.MaxPerKeyMultiplier);

        var dorm314 = new MongoId("5780cf7f2459777de4559322");
        var dorm206 = new MongoId("5780cfa52459777dfb276eb1");
        var unknownKey = new MongoId("593962ca86f774068014d9af");
        var labsCard = new MongoId("5c94bbff86f7747ee735c08f");
        var redCard = new MongoId("5c1d0efb86f7744baf2e7b7b");
        var machineryKey = new MongoId("5937ee6486f77408994ba448");
        var dorm114 = new MongoId("5780cf942459777df90dcb72");

        // 1. Identical additive resolution across all 5 presets (Hardcore, Balanced, Casual, Maniac, Custom)
        foreach (string preset in new[] { "Hardcore", "Balanced", "Casual", "Maniac", "Custom" })
        {
            var (cleanLogger, cleanRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings resolved = ConfigLoader.Resolve(
                new KeysInLootConfig
                {
                    Preset = preset,
                    ExcludedKeys = ["  5780CF7F2459777DE4559322  "],
                    KeyMultipliers = new Dictionary<string, double?>
                    {
                        ["5780CFA52459777DFB276EB1"] = 3.5,
                        [unknownKey.ToString()] = 0.0,
                        [labsCard.ToString()] = 1.0,
                        [redCard.ToString()] = null
                    }
                },
                cleanLogger);

            Assert.DoesNotContain(cleanRecorder.Entries, static e => e.Level is "Warning" or "Error");
            Assert.True(resolved.IsKeyExcluded(dorm314));
            Assert.True(resolved.IsKeyExcluded(unknownKey)); // 0.0 folded into ExcludedKeys
            Assert.False(resolved.IsKeyExcluded(dorm206));
            Assert.False(resolved.IsKeyExcluded(labsCard));
            Assert.False(resolved.IsKeyExcluded(redCard));

            // Disjoint invariant & explicit 1.0 retention
            Assert.False(resolved.ExcludedKeys.Overlaps(resolved.KeyMultipliers.Keys));
            Assert.All(resolved.KeyMultipliers.Values, static v => Assert.True(v > 0.0 && v <= BalanceConstants.MaxPerKeyMultiplier));
            Assert.Equal(0.0, resolved.GetUserKeyMultiplier(dorm314));
            Assert.Equal(0.0, resolved.GetUserKeyMultiplier(unknownKey));
            Assert.Equal(3.5, resolved.GetUserKeyMultiplier(dorm206));
            Assert.True(resolved.KeyMultipliers.ContainsKey(labsCard));
            Assert.Equal(1.0, resolved.GetUserKeyMultiplier(labsCard));
            Assert.False(resolved.KeyMultipliers.ContainsKey(redCard)); // null treated as unset
            Assert.Equal(1.0, resolved.GetUserKeyMultiplier(redCard));
        }

        // 2. Clamping [0..1000], NaN/Infinity guards, null/empty/malformed skip, case-duplicate warn-once, and overlap warn-once
        var (warnLogger, warnRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings noisy = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Balanced",
                ExcludedKeys =
                [
                    null,
                    "",
                    "   ",
                    "not-a-hex-id",
                    "not-a-hex-id",
                    "5780cf7f2459777de4559322",
                    "5780CF7F2459777DE4559322",
                    "5780cf7f2459777de4559322",
                    unknownKey.ToString()
                ],
                KeyMultipliers = new Dictionary<string, double?>
                {
                    ["bad-mult-key"] = 2.0,
                    ["5780cf7f2459777de4559322"] = 5.0, // overlaps excludedKeys -> warn once, excludedKeys wins
                    [unknownKey.ToString()] = 0.0,      // overlaps excludedKeys with 0.0 -> agrees on exclusion, no overlap conflict
                    ["5780cfa52459777dfb276eb1"] = 2.0,
                    ["5780CFA52459777DFB276EB1"] = 4.0, // case-duplicate in keyMultipliers -> warn once, latest wins
                    [labsCard.ToString()] = 9999.0,     // clamped to 1000.0
                    [redCard.ToString()] = -2.5,        // clamped to 0.0 -> folded into ExcludedKeys
                    [machineryKey.ToString()] = double.PositiveInfinity, // non-finite -> fallback 1.0
                    [dorm114.ToString()] = double.NaN                    // non-finite -> fallback 1.0
                }
            },
            warnLogger);

        Assert.False(noisy.ExcludedKeys.Overlaps(noisy.KeyMultipliers.Keys));
        Assert.True(noisy.IsKeyExcluded(dorm314));
        Assert.Equal(0.0, noisy.GetUserKeyMultiplier(dorm314));
        Assert.True(noisy.IsKeyExcluded(unknownKey));
        Assert.True(noisy.IsKeyExcluded(redCard));
        Assert.Equal(4.0, noisy.GetUserKeyMultiplier(dorm206));
        Assert.Equal(1000.0, noisy.GetUserKeyMultiplier(labsCard));
        Assert.Equal(1.0, noisy.GetUserKeyMultiplier(machineryKey));
        Assert.Equal(1.0, noisy.GetUserKeyMultiplier(dorm114));

        // Verify warn-once counts (no duplicate warnings on repeated nulls or repeated hex case variants)
        Assert.Single(warnRecorder.Entries, static e => e.Level == "Warning" && e.Message.Contains("null or empty", StringComparison.OrdinalIgnoreCase));
        Assert.Single(warnRecorder.Entries, static e => e.Level == "Warning" && e.Message.Contains("not-a-hex-id", StringComparison.Ordinal));
        Assert.Single(warnRecorder.Entries, static e => e.Level == "Warning" && e.Message.Contains("bad-mult-key", StringComparison.Ordinal));
        Assert.Single(warnRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("Duplicate", StringComparison.Ordinal) && e.Message.Contains(dorm314.ToString(), StringComparison.OrdinalIgnoreCase) && e.Message.Contains("excludedKeys", StringComparison.Ordinal));
        Assert.Single(warnRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("Duplicate", StringComparison.Ordinal) && e.Message.Contains(dorm206.ToString(), StringComparison.OrdinalIgnoreCase) && e.Message.Contains("keyMultipliers", StringComparison.Ordinal));
        Assert.Single(warnRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("excludedKeys", StringComparison.Ordinal) && e.Message.Contains("keyMultipliers", StringComparison.Ordinal) && e.Message.Contains(dorm314.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(warnRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains(unknownKey.ToString(), StringComparison.OrdinalIgnoreCase));

        // 3. config.user.jsonc DOM overlay stress-test: null clears base keyMultipliers entry (even across hex casing) without fallback
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_user_keyovr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");
            string userConfigPath = System.IO.Path.Combine(tempDir, "config.user.jsonc");

            File.WriteAllText(
                configPath,
                $$$"""
                {
                  "configVersion": 4,
                  "enabled": true,
                  "preset": "Balanced",
                  "excludedKeys": [
                    "{{{dorm314}}}",
                    "{{{unknownKey}}}"
                  ],
                  "keyMultipliers": {
                    "{{{dorm206}}}": 5.0,
                    "{{{labsCard}}}": 2.5,
                    "{{{redCard}}}": 10.0
                  }
                }
                """,
                Encoding.UTF8);

            File.WriteAllText(
                userConfigPath,
                $$$"""
                {
                  "excludedKeys": [
                    "{{{unknownKey}}}"
                  ],
                  "keyMultipliers": {
                    "{{{dorm206.ToString().ToUpperInvariant()}}}": null,
                    "{{{labsCard}}}": 0.0,
                    "{{{machineryKey}}}": 0.35
                  }
                }
                """,
                Encoding.UTF8);

            var (overlayLogger, overlayRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings merged = ConfigLoader.Load(tempDir, overlayLogger);

            Assert.DoesNotContain(overlayRecorder.Entries, static e => e.Level is "Warning" or "Error");
            Assert.False(merged.IsKeyExcluded(dorm314)); // array replaced by user overlay
            Assert.True(merged.IsKeyExcluded(unknownKey));
            Assert.True(merged.IsKeyExcluded(labsCard)); // 0.0 folded into ExcludedKeys
            Assert.False(merged.KeyMultipliers.ContainsKey(dorm206)); // cleared via null in config.user.jsonc!
            Assert.Equal(1.0, merged.GetUserKeyMultiplier(dorm206));
            Assert.Equal(10.0, merged.GetUserKeyMultiplier(redCard)); // preserved from base config.jsonc!
            Assert.Equal(0.35, merged.GetUserKeyMultiplier(machineryKey));

            // Root-level null in config.user.jsonc clears entire excludedKeys / keyMultipliers sections cleanly
            File.WriteAllText(
                userConfigPath,
                """{ "excludedKeys": null, "keyMultipliers": null }""",
                Encoding.UTF8);
            var (clearAllLogger, clearAllRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings clearedAll = ConfigLoader.Load(tempDir, clearAllLogger);
            Assert.Empty(clearedAll.ExcludedKeys);
            Assert.Empty(clearedAll.KeyMultipliers);
            Assert.DoesNotContain(clearAllRecorder.Entries, static e => e.Level is "Warning" or "Error");

            // Invalid non-number/non-null type inside keyMultipliers in config.user.jsonc falls back to base config.jsonc cleanly
            File.WriteAllText(
                userConfigPath,
                $$$"""{ "keyMultipliers": { "{{{dorm206}}}": "five" } }""",
                Encoding.UTF8);
            var (badOverlayLogger, badOverlayRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings fallbackToBase = ConfigLoader.Load(tempDir, badOverlayLogger);
            Assert.True(fallbackToBase.IsKeyExcluded(dorm314));
            Assert.Equal(5.0, fallbackToBase.GetUserKeyMultiplier(dorm206));
            Assert.Contains(badOverlayRecorder.Entries, static e => e.Level == "Warning" && e.Message.Contains("config.user.jsonc", StringComparison.Ordinal));

            // Base config with duplicate hex casings & whitespace-padded IDs: user null-clear or override removes all matching siblings
            File.WriteAllText(
                configPath,
                $$$"""
                {
                  "configVersion": 4,
                  "enabled": true,
                  "preset": "Balanced",
                  "keyMultipliers": {
                    "{{{dorm206.ToString().ToUpperInvariant()}}}": 3.0,
                    "{{{dorm206}}}": 2.0,
                    " {{{labsCard}}} ": 4.0
                  }
                }
                """,
                Encoding.UTF8);

            File.WriteAllText(
                userConfigPath,
                $$$"""
                {
                  "keyMultipliers": {
                    "{{{dorm206.ToString().ToUpperInvariant()}}}": null,
                    "{{{labsCard}}}": 7.5
                  }
                }
                """,
                Encoding.UTF8);

            var (dupBaseLogger, dupBaseRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings dedupedOverlay = ConfigLoader.Load(tempDir, dupBaseLogger);
            Assert.False(dedupedOverlay.KeyMultipliers.ContainsKey(dorm206));
            Assert.Equal(1.0, dedupedOverlay.GetUserKeyMultiplier(dorm206));
            Assert.Equal(7.5, dedupedOverlay.GetUserKeyMultiplier(labsCard));
            Assert.DoesNotContain(dupBaseRecorder.Entries, static e => e.Level is "Warning" or "Error");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_WishlistKeyFocus_ShouldDefaultOffAcrossAllPresets_ClampBounds_AndMergeUserOverrides()
    {
        Assert.Equal(8, BalanceConstants.MaxEffectiveWishlistKeys);
        Assert.Equal(2.5, BalanceConstants.DefaultWishlistKeyBoostMultiplier);

        foreach (string preset in new[] { "Hardcore", "Balanced", "Casual", "Maniac", "Custom" })
        {
            var (cleanLogger, cleanRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings defaults = ConfigLoader.Resolve(new KeysInLootConfig { Preset = preset }, cleanLogger);
            Assert.False(defaults.EnableWishlistKeyBoost);
            Assert.Equal(2.5, defaults.WishlistKeyBoostMultiplier);
            Assert.DoesNotContain(cleanRecorder.Entries, static e => e.Level is "Warning" or "Error");
        }

        var (warnLogger, warnRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings clampedLow = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Balanced",
                EnableWishlistKeyBoost = true,
                WishlistKeyBoostMultiplier = 0.4
            },
            warnLogger);
        Assert.True(clampedLow.EnableWishlistKeyBoost);
        Assert.Equal(1.0, clampedLow.WishlistKeyBoostMultiplier);
        Assert.Single(warnRecorder.Entries, static e => e.Level == "Warning" && e.Message.Contains("wishlistKeyBoostMultiplier", StringComparison.Ordinal));

        var (nanLogger, nanRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings sanitizedNan = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                Preset = "Balanced",
                EnableWishlistKeyBoost = true,
                WishlistKeyBoostMultiplier = double.NaN
            },
            nanLogger);
        Assert.Equal(2.5, sanitizedNan.WishlistKeyBoostMultiplier);
        Assert.Single(nanRecorder.Entries, static e => e.Level == "Warning" && e.Message.Contains("wishlistKeyBoostMultiplier", StringComparison.Ordinal));

        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_wish_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                System.IO.Path.Combine(tempDir, "config.user.jsonc"),
                """{ "enableWishlistKeyBoost": true, "wishlistKeyBoostMultiplier": 3.25 }""",
                Encoding.UTF8);
            var (overlayLogger, overlayRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings loaded = ConfigLoader.Load(tempDir, overlayLogger);
            Assert.True(loaded.EnableWishlistKeyBoost);
            Assert.Equal(3.25, loaded.WishlistKeyBoostMultiplier);
            Assert.DoesNotContain(overlayRecorder.Entries, static e => e.Level is "Warning" or "Error");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_And_KeyCatalog_ShouldSupportLegacyApexAndJackpotAliasesWithoutWarnings()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_legacy_alias_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Legacy keys in config.user.jsonc must override new canonical defaults in config.jsonc with zero warnings.
            File.WriteAllText(
                System.IO.Path.Combine(tempDir, "config.user.jsonc"),
                """
                {
                  "preset": "Custom",
                  "badLuckIncludeJackpotKeys": true,
                  "exemptJackpotKeysFromDampening": false,
                  "custom": {
                    "exemptJackpotKeysFromDampening": false,
                    "levelCurve": { "apexAtMin": 0.42 },
                    "tierRatios": {
                      "key": { "apex": 0.25 },
                      "keycard": { "apex": 0.11 },
                      "safeKey": { "apex": 0.33 },
                      "safeKeycard": { "apex": 0.22 }
                    }
                  }
                }
                """,
                Encoding.UTF8);

            var (userAliasLogger, userAliasRec) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings mergedLegacy = ConfigLoader.Load(tempDir, userAliasLogger);
            Assert.True(mergedLegacy.BadLuckIncludeMarkedAndKeycards);
            Assert.False(mergedLegacy.SmartRules.ExemptKeycardsAndLimitedKeys);
            Assert.Equal(0.42, mergedLegacy.SmartRules.LevelCurve.UltraRareAtMin, precision: 6);
            Assert.Equal(0.25, mergedLegacy.TierRatios.Key.UltraRare, precision: 6);
            Assert.Equal(0.11, mergedLegacy.TierRatios.Keycard.UltraRare, precision: 6);
            Assert.Equal(0.33, mergedLegacy.TierRatios.SafeKey.UltraRare, precision: 6);
            Assert.Equal(0.22, mergedLegacy.TierRatios.SafeKeycard.UltraRare, precision: 6);
            Assert.DoesNotContain(
                userAliasRec.Entries,
                static e => e.Level is "Warning" or "Error" && !e.Message.Contains("Section 3", StringComparison.Ordinal));

            // 2. Canonical keys take precedence when both canonical and legacy keys appear together, with zero warnings.
            File.WriteAllText(
                System.IO.Path.Combine(tempDir, "config.user.jsonc"),
                """
                {
                  "preset": "Custom",
                  "badLuckIncludeMarkedAndKeycards": false,
                  "badLuckIncludeJackpotKeys": true,
                  "exemptKeycardsAndLimitedKeys": null,
                  "exemptJackpotKeysFromDampening": false,
                  "custom": {
                    "exemptKeycardsAndLimitedKeys": true,
                    "exemptJackpotKeysFromDampening": false,
                    "levelCurve": { "ultraRareAtMin": 0.25, "apexAtMin": 0.88 },
                    "tierRatios": { "key": { "ultraRare": 0.19, "apex": 0.99 } }
                  }
                }
                """,
                Encoding.UTF8);

            var (bothLogger, bothRec) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings canonicalWins = ConfigLoader.Load(tempDir, bothLogger);
            Assert.False(canonicalWins.BadLuckIncludeMarkedAndKeycards);
            Assert.True(canonicalWins.SmartRules.ExemptKeycardsAndLimitedKeys);
            Assert.Equal(0.25, canonicalWins.SmartRules.LevelCurve.UltraRareAtMin, precision: 6);
            Assert.Equal(0.19, canonicalWins.TierRatios.Key.UltraRare, precision: 6);
            Assert.DoesNotContain(bothRec.Entries, static e => e.Level is "Warning" or "Error");

            // 3. Standalone legacy config.jsonc (without config.user.jsonc) loads cleanly with zero warnings.
            File.Delete(System.IO.Path.Combine(tempDir, "config.user.jsonc"));
            File.WriteAllText(
                System.IO.Path.Combine(tempDir, "config.jsonc"),
                """
                {
                  "configVersion": 4,
                  "preset": "Custom",
                  "badLuckIncludeJackpotKeys": true,
                  "custom": {
                    "exemptJackpotKeysFromDampening": false,
                    "levelCurve": { "apexAtMin": 0.35 },
                    "tierRatios": { "safeKey": { "apex": 0.44 } }
                  }
                }
                """,
                Encoding.UTF8);

            var (baseLegacyLogger, baseLegacyRec) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ResolvedSettings baseLegacy = ConfigLoader.Load(tempDir, baseLegacyLogger);
            Assert.True(baseLegacy.BadLuckIncludeMarkedAndKeycards);
            Assert.False(baseLegacy.SmartRules.ExemptKeycardsAndLimitedKeys);
            Assert.Equal(0.35, baseLegacy.SmartRules.LevelCurve.UltraRareAtMin, precision: 6);
            Assert.Equal(0.44, baseLegacy.TierRatios.SafeKey.UltraRare, precision: 6);
            Assert.DoesNotContain(baseLegacyRec.Entries, static e => e.Level is "Warning" or "Error");

            // 4. Legacy "rarity": "apex" in data/key_catalog.jsonc maps cleanly to KeyRarity.UltraRare.
            string dataDir = System.IO.Path.Combine(tempDir, "data");
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(
                System.IO.Path.Combine(dataDir, "key_catalog.jsonc"),
                """{"schemaVersion":1,"keys":[{"id":"5780cf7f2459777de4559322","name":"Dorm room 314 marked key","kind":"key","rarity":"apex","isMapEntryKey":false,"exemptFromDampening":true,"homeMaps":["bigmap"],"questIds":["59674cd986f7744ab26e32f2"]}]}""",
                Encoding.UTF8);

            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();
            var (catLogger, catRec) = TestLoggerProxy.CreateRecording<KeyCatalog>();
            var catalog = new KeyCatalog(
                new ConfigProvider(baseLegacy, tempDir),
                env.TemplateTable,
                new ItemFilterService(env.ItemConfig),
                catLogger);
            catalog.Hydrate();
            Assert.Equal(KeyRarity.UltraRare, catalog.ById[new MongoId("5780cf7f2459777de4559322")].Rarity);
            Assert.DoesNotContain(catRec.Entries, static e => e.Level is "Warning" or "Error");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Spt50_CatalogGuards_WithheldQuests_And_VariantMapRouting_ShouldBlockStoryAndCraftedKeys_PreserveCuratedRewardBlacklistedKeys_AndInheritVariantMaps()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

        var specialSlotStoryRfidId = new MongoId("67c033719dacd7c19f0f9f46");
        var unremovableStoryKeyId = new MongoId("67c033fd0610e91bea056998");
        var uncuratedRewardBlacklistedId = new MongoId("a11111111111111111111111");
        var uncuratedValidModdedKeyId = new MongoId("a22222222222222222222222");
        var rustedBloodyKeyId = new MongoId("64d4b23dc1b37504b41ac2b6"); // curated key in static rewardItemBlacklist

        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable, specialSlotStoryRfidId, BalanceConstants.KeycardBaseclassId, handbookPrice: 120_000.0, rarityPvE: "Superrare", maxUses: 1, name: "StorySpecialSlotRfid");
        env.TemplateTable.Items[specialSlotStoryRfidId].Properties.IsSpecialSlotOnly = true;

        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable, unremovableStoryKeyId, BalanceConstants.KeyMechanicalBaseclassId, handbookPrice: 80_000.0, rarityPvE: "Rare", maxUses: 1, name: "StoryUnremovableKey");
        env.TemplateTable.Items[unremovableStoryKeyId].Properties.IsUnRemovable = true;

        foreach (MongoId blockedVanillaId in BalanceConstants.ExcludedVanillaStoryAndCraftedKeyIds)
        {
            SptDatabaseLoader.RegisterModdedKeyTemplate(
                env.TemplateTable, blockedVanillaId, BalanceConstants.KeyMechanicalBaseclassId, handbookPrice: 95_000.0, rarityPvE: "Superrare", maxUses: 10, name: $"Blocked_{blockedVanillaId}");
        }

        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable, uncuratedRewardBlacklistedId, BalanceConstants.KeyMechanicalBaseclassId, handbookPrice: 75_000.0, rarityPvE: "Rare", maxUses: 20, name: "UncuratedRewardBlacklisted");
        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable, uncuratedValidModdedKeyId, BalanceConstants.KeyMechanicalBaseclassId, handbookPrice: 75_000.0, rarityPvE: "Rare", maxUses: 20, name: "UncuratedValidModded");

        env.ItemConfig.RewardItemBlacklist.Add(uncuratedRewardBlacklistedId);
        env.ItemConfig.RewardItemBlacklist.Add(rustedBloodyKeyId);

        var activeQuestId = new MongoId("b11111111111111111111111");
        var withheldQuestId = new MongoId("b22222222222222222222222");
        var retiredQuestId = new MongoId("b33333333333333333333333");
        env.QuestConfig.WithheldQuests.Add(withheldQuestId);
        env.QuestConfig.RetiredQuests.Add(retiredQuestId);

        Quest MakeFindQuest(MongoId qid, MongoId targetKeyId)
        {
            var cond = (QuestCondition)RuntimeHelpers.GetUninitializedObject(typeof(QuestCondition));
            cond.Id = new MongoId();
            cond.ConditionType = "FindItem";
            cond.Target = new SPTarkov.Server.Core.Utils.Json.ListOrT<string>([targetKeyId.ToString()], null);
            var q = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            q.Id = qid;
            q.Name = $"{qid} name";
            q.Conditions = new QuestConditionTypes { AvailableForStart = [], AvailableForFinish = [cond], Fail = [] };
            return q;
        }

        typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(
            env.TemplateTable,
            new Dictionary<MongoId, Quest>
            {
                [activeQuestId] = MakeFindQuest(activeQuestId, uncuratedValidModdedKeyId),
                [withheldQuestId] = MakeFindQuest(withheldQuestId, uncuratedValidModdedKeyId),
                [retiredQuestId] = MakeFindQuest(retiredQuestId, uncuratedValidModdedKeyId)
            });

        var cfgProvider = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory);
        var catalog = new KeyCatalog(
            cfgProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            env.QuestConfig,
            TestLoggerProxy.Create<KeyCatalog>());
        catalog.Hydrate();

        // 1. Story, explicit 9 non-world 5.0 keys, and uncurated reward-blacklisted keys are rejected; curated Rusted bloody & valid modded stay
        Assert.False(catalog.ById.ContainsKey(specialSlotStoryRfidId));
        Assert.False(catalog.ById.ContainsKey(unremovableStoryKeyId));
        foreach (MongoId blockedVanillaId in BalanceConstants.ExcludedVanillaStoryAndCraftedKeyIds)
        {
            Assert.False(catalog.ById.ContainsKey(blockedVanillaId));
        }
        Assert.False(catalog.ById.ContainsKey(uncuratedRewardBlacklistedId));
        Assert.True(catalog.ById.ContainsKey(rustedBloodyKeyId));
        Assert.True(catalog.ById.ContainsKey(uncuratedValidModdedKeyId));

        // 2. Withheld and retired quests are filtered out of discovered QuestIds while active quest is discovered
        Assert.Contains(activeQuestId, (IEnumerable<MongoId>)catalog.ById[uncuratedValidModdedKeyId].QuestIds);
        Assert.DoesNotContain(withheldQuestId, (IEnumerable<MongoId>)catalog.ById[uncuratedValidModdedKeyId].QuestIds);
        Assert.DoesNotContain(retiredQuestId, (IEnumerable<MongoId>)catalog.ById[uncuratedValidModdedKeyId].QuestIds);

        // 3. Default & variant map multiplier routing (icebreaker 1.25x; laboratory_dark/laboratory_event inherit laboratory without clobbering variant overrides)
        ResolvedSettings defaults = cfgProvider.Settings;
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("icebreaker", defaults.MapMultipliers));
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("Icebreaker", defaults.MapMultipliers));
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("laboratory_dark", defaults.MapMultipliers));
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("LaboratoryDark", defaults.MapMultipliers));
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("laboratory_event", defaults.MapMultipliers));
        Assert.Equal(1.0, ContainerLootFeature.ResolveMapMultiplier("factory_event", defaults.MapMultipliers));

        ResolvedSettings customParentOnly = ConfigLoader.Resolve(new KeysInLootConfig
        {
            MapMultipliers = new Dictionary<string, double> { ["laboratory"] = 2.1 }
        });
        Assert.Equal(2.1, ContainerLootFeature.ResolveMapMultiplier("laboratory_dark", customParentOnly.MapMultipliers));

        ResolvedSettings customVariantOverride = ConfigLoader.Resolve(new KeysInLootConfig
        {
            MapMultipliers = new Dictionary<string, double>
            {
                ["laboratory"] = 2.1,
                ["laboratory_dark"] = 0.4
            }
        });
        Assert.Equal(2.1, customVariantOverride.MapMultipliers["laboratory"]);
        Assert.Equal(0.4, customVariantOverride.MapMultipliers["laboratory_dark"]);
        Assert.Equal(2.1, ContainerLootFeature.ResolveMapMultiplier("laboratory", customVariantOverride.MapMultipliers));
        Assert.Equal(0.4, ContainerLootFeature.ResolveMapMultiplier("laboratory_dark", customVariantOverride.MapMultipliers));
        Assert.Equal(2.1, ContainerLootFeature.ResolveMapMultiplier("laboratory_event", customVariantOverride.MapMultipliers));

        // 4. Variant home-map affinity (laboratory_dark/laboratory_event -> laboratory; factory_event -> factory4_day/factory4_night)
        KeyDescriptor labsNonEntryKey = catalog.Keys.First(static k => !k.IsMapEntryKey && k.HomeMaps.Contains("laboratory"));
        KeyDescriptor labsEntryCard = catalog.ById[new MongoId("5c94bbff86f7747ee735c08f")];
        KeyDescriptor factoryKey = catalog.ById[new MongoId("5448ba0b4bdc2d02308b456c")];

        Assert.True(MapSlugResolver.MatchesHomeMap(labsNonEntryKey, "laboratory_dark"));
        Assert.True(MapSlugResolver.MatchesHomeMap(labsNonEntryKey, "LaboratoryDark"));
        Assert.True(MapSlugResolver.MatchesHomeMap(labsNonEntryKey, "laboratory_event"));
        Assert.False(MapSlugResolver.MatchesHomeMap(labsNonEntryKey, "factory_event"));
        Assert.False(MapSlugResolver.MatchesHomeMap(labsEntryCard, "laboratory_dark"));
        Assert.True(MapSlugResolver.MatchesHomeMap(factoryKey, "factory_event"));
        Assert.True(MapSlugResolver.MatchesHomeMap(factoryKey, "FactoryEvent"));
        Assert.False(MapSlugResolver.MatchesHomeMap(factoryKey, "laboratory_dark"));

        var homeFeature = new HomeMapAffinityFeature();
        var jacketTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);
        Assert.Equal(1.6, homeFeature.Evaluate(labsNonEntryKey, jacketTarget, RaidSnapshot.Empty("laboratory_dark"), defaults));
        Assert.Equal(1.6, homeFeature.Evaluate(factoryKey, jacketTarget, RaidSnapshot.Empty("factory_event"), defaults));
        Assert.Equal(1.0, homeFeature.Evaluate(labsEntryCard, jacketTarget, RaidSnapshot.Empty("laboratory_dark"), defaults));
    }

    private static void AddModdedKeyTemplate(
        TemplateTable table,
        MongoId id,
        MongoId parentId,
        string rarityPvE,
        double hbPrice,
        int maxUses) =>
        SptDatabaseLoader.RegisterModdedKeyTemplate(table, id, parentId, hbPrice, rarityPvE, maxUses, $"Modded_{id}");
}
