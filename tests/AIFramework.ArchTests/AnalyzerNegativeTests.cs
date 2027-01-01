using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading.Tasks;
using AIFramework.Analyzer;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AIFramework.ArchTests
{
    /// <summary>
    /// AIF001~AIF004 的负向编译回归：每条规则都用「真实程序集名门禁 + 内存 CSharpCompilation」跑真分析器。
    /// 所有被禁命名空间都在同一份源码里自带 stub 声明，避免「符号解析不到 → 一条诊断都没有」的假绿；
    /// 每个用例在断言诊断前先断言内存编译零错误，避免语法写错导致的假红。
    /// </summary>
    public sealed class AnalyzerNegativeTests
    {
        /// <summary>AIF001 / AIF004 的唯一生效程序集名。</summary>
        private const string FeaturesAssemblyName = "AIFramework.Features";

        /// <summary>AIF002 / AIF003 白名单中的一个代表性程序集名。</summary>
        private const string ContractsAssemblyName = "AIFramework.Contracts";

        /// <summary>白名单中的一个强实时内核程序集名。</summary>
        private const string RealtimeAssemblyName = "AIFramework.Kernel.Realtime";

        /// <summary>不在任何白名单里的第三方/宿主程序集名，用来验证门禁真的按程序集名生效。</summary>
        private const string ForeignAssemblyName = "My.Sandbox";

        /// <summary>
        /// AIF001 正例源码：SliceA 既 <c>using</c> 了 SliceB，又把 SliceB 的类型用作字段类型，
        /// 两处引用点都会被分析器看到。
        /// </summary>
        internal const string CrossSliceProbeSource = @"
namespace AIFramework.Features.SliceA
{
    using AIFramework.Features.SliceB;

    public sealed class Probe
    {
        public AIFramework.Features.SliceB.Widget W;
    }
}

namespace AIFramework.Features.SliceB
{
    public sealed class Widget
    {
        public static string Label => ""x"";
    }
}
";

        /// <summary>Interactions 需显式白名单，未登记的 using 及类型引用均报错。</summary>
        internal const string InteractionsSliceProbeSource = @"
namespace AIFramework.Features.Interactions
{
    using AIFramework.Features.SliceB;

    public sealed class Interaction_X
    {
        public AIFramework.Features.SliceB.Widget W;
    }
}

namespace AIFramework.Features.SliceB
{
    public sealed class Widget
    {
        public static string Label => ""x"";
    }
}
";

        /// <summary>AIF001 放行反例：同切片内部的子命名空间互引 + 引用 Contracts，两者都不算跨切片。</summary>
        internal const string SameSliceAndContractsProbeSource = @"
namespace AIFramework.Features.SliceA
{
    public sealed class Widget
    {
        public static string Label => ""x"";
    }
}

namespace AIFramework.Features.SliceA.Tabs
{
    using AIFramework.Contracts.Cqe;
    using AIFramework.Features.SliceA;

    public sealed class TabProbe
    {
        public Widget W;
        public ICqeBus Bus;
    }
}
";

        /// <summary>AIF004 正例源码：Features 切片 <c>using AIFramework.Core</c> 并使用其中的类型。</summary>
        internal const string ForbiddenLayerProbeSource = @"
namespace AIFramework.Core
{
    public sealed class CqeBus
    {
    }
}

namespace AIFramework.Features.SliceA
{
    using AIFramework.Core;

    public sealed class Probe
    {
        public CqeBus Bus;
    }
}
";

        /// <summary>
        /// AIF001 + AIF004 合并夹具：在 Features 程序集里同时跨切片、又引 Core。
        /// 它同时充当「门禁关闭时必须 0 诊断」的对照物 —— 如果夹具本身写坏了，
        /// 门禁用例会假绿，所以另有正例断言它确实会违规。
        /// </summary>
        internal const string CrossSliceAndLayerProbeSource = @"
namespace AIFramework.Core
{
    public sealed class CqeBus
    {
    }
}

namespace AIFramework.Features.SliceA
{
    using AIFramework.Core;
    using AIFramework.Features.SliceB;

    public sealed class Probe
    {
        public AIFramework.Features.SliceB.Widget W;
        public CqeBus Bus;
    }
}

namespace AIFramework.Features.SliceB
{
    public sealed class Widget
    {
        public static string Label => ""x"";
    }
}
";

        /// <summary>AIF002 正例源码：纯逻辑程序集里出现 UnityEngine 的 using 与使用点。</summary>
        internal const string EngineReferenceProbeSource = @"
namespace UnityEngine
{
    public sealed class MonoBehaviour
    {
    }
}

namespace ContractProbe
{
    using UnityEngine;

    public sealed class Boot
    {
        public MonoBehaviour M;
    }
}
";

        /// <summary>AIF003 正例源码：直接读系统墙钟时间。</summary>
        internal const string DateTimeNowProbeSource = @"
namespace KernelProbe
{
    public static class WallClock
    {
        public static System.DateTime Now() => System.DateTime.Now;
    }
}
";

        /// <summary>AIF003 正例源码：无参 <c>new System.Random()</c> 是非确定性随机源。</summary>
        internal const string UnseededRandomProbeSource = @"
namespace KernelProbe
{
    public static class Dice
    {
        public static System.Random Create() => new System.Random();
    }
}
";

        /// <summary>AIF003 放行反例：带种子的 Random、DateTime 上的确定性成员、System.Math 都不该报。</summary>
        internal const string DeterministicApiProbeSource = @"
namespace KernelProbe
{
    public static class Deterministic
    {
        public static System.Random Seeded() => new System.Random(42);

        public static int DaysInJanuary2020() => System.DateTime.DaysInMonth(2020, 1);

        public static int Max(int a, int b) => System.Math.Max(a, b);

        public static System.DateTime Origin => System.DateTime.MinValue;
    }
}
";

        /// <summary>AIF003 放行反例：常见确定性 API、带种子随机与 nameof 均不该报。</summary>
        internal const string AdditionalDeterministicApiProbeSource = @"
namespace KernelProbe
{
    using System;
    using System.Diagnostics;
    using static System.DateTime;
    using static System.Guid;

    public static class Deterministic
    {
        public static System.Random SeededQualified() => new System.Random(42);

        public static Random SeededShort() => new Random(7);

        public static System.Guid EmptyGuid() => System.Guid.Empty;

        public static System.Guid ParsedGuid() => System.Guid.Parse(""00000000-0000-0000-0000-000000000000"");

        public static System.DateTimeOffset UnixEpoch() => System.DateTimeOffset.UnixEpoch;

        public static Stopwatch NewStopwatch() => new Stopwatch();

        public static long Frequency() => Stopwatch.Frequency;

        public static string QualifiedTodayName() => nameof(System.DateTime.Today);

        public static string QualifiedNewGuidName() => nameof(System.Guid.NewGuid);

        public static string StaticTodayName() => nameof(Today);

        public static string StaticNewGuidName() => nameof(NewGuid);
    }
}
";

        /// <summary>AIF003 放行反例：仅在名字上与系统 API 相同的自定义类型及成员。</summary>
        internal const string SameNamedCustomTypeProbeSource = @"
namespace KernelProbe
{
    public sealed class DateTime
    {
        public static DateTime Now => new DateTime();
        public static DateTime UtcNow => new DateTime();
        public static DateTime Today => new DateTime();
    }

    public sealed class DateTimeOffset
    {
        public static DateTimeOffset Now => new DateTimeOffset();
        public static DateTimeOffset UtcNow => new DateTimeOffset();
    }

    public sealed class Environment
    {
        public static int TickCount => 0;
        public static long TickCount64 => 0;
    }

    public sealed class Random
    {
        public static Random Shared => new Random();
    }

    public sealed class Guid
    {
        public static Guid NewGuid() => new Guid();
    }

    public sealed class Stopwatch
    {
        public static Stopwatch StartNew() => new Stopwatch();
        public static long GetTimestamp() => 0;
    }

    public static class Probe
    {
        public static void UseAll()
        {
            _ = DateTime.Now;
            _ = DateTime.UtcNow;
            _ = DateTime.Today;
            _ = DateTimeOffset.Now;
            _ = DateTimeOffset.UtcNow;
            _ = Environment.TickCount;
            _ = Environment.TickCount64;
            _ = Random.Shared;
            _ = new Random();
            _ = Guid.NewGuid();
            _ = Stopwatch.StartNew();
            _ = Stopwatch.GetTimestamp();
        }
    }
}
";

        /// <summary>干净源码：Features 切片只依赖 Contracts 契约，自身命名空间自洽。</summary>
        internal const string CleanFeaturesProbeSource = @"
namespace AIFramework.Features.SliceA
{
    using AIFramework.Contracts.Cqe;

    public sealed class Handler
    {
        public ICqeBus Bus;
    }
}
";

        [Fact]
        public async Task CrossSliceReference_InFeaturesAssembly_ReportsAIF001()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeFeaturesAsync(CrossSliceProbeSource);

            // 显式论证条数：源码里只有两个引用点 —— using 指令一处、字段类型一处。
            // 分析器对限定名链只取最右叶子、对 using 内部标识符直接跳过，所以条数一旦多于 2
            // 就说明去重逻辑坏了（AIFramework / Features / SliceB 这些段被重复报点）。
            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 2);
        }

        [Fact]
        public async Task UnlistedInteractionsSlice_CannotReferenceOtherSlices()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeFeaturesAsync(InteractionsSliceProbeSource);

            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 2);
        }

        [Theory]
        [InlineData("AIFramework.Features.Moba_Fireball", "AIFramework.Features.Moba_Shield", 2)]
        [InlineData("AIFramework.Features.SliceA", "AIFramework.Features.Interactions.Example", 2)]
        [InlineData("AIFramework.Features.Interactions.First", "AIFramework.Features.Interactions.Second", 2)]
        [InlineData("AIFramework.Features", "AIFramework.Features.SliceA", 3)]
        [InlineData("AIFramework.Features.SliceA", "AIFramework.Features", 3)]
        [InlineData("Shared", "AIFramework.Features.SliceA", 3)]
        public async Task CrossSliceIncludingAliasAndRoot_ReportsAIF001(string source, string target, int expected)
        {
            string code = $@"
namespace {source}
{{
    using Alias = {target}.Widget;
    public sealed class Probe {{ public Alias Value; }}
}}

namespace {target}
{{
    public sealed class Widget {{ }}
}}
";
            AssertDiagnosticCount(await AnalyzeFeaturesAsync(code), DiagnosticIds.CrossSlice, expected);
        }

        [Fact]
        public async Task SameSliceAndContractsReferences_AreNotCrossSlice_WithoutAIF001()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeFeaturesAsync(SameSliceAndContractsProbeSource);

            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 0);
            AssertDiagnosticCount(diagnostics, DiagnosticIds.ForbiddenLayerReference, 0);
        }

        [Fact]
        public async Task UsingAliasWithCrossSliceTypeArgument_ReportsAIF001()
        {
            const string code = @"
namespace AIFramework.Features.SliceA
{
    using Widgets = System.Collections.Generic.List<AIFramework.Features.SliceB.Widget>;
    public sealed class Probe { public Widgets Values; }
}

namespace AIFramework.Features.SliceB
{
    public sealed class Widget { }
}
";
            AssertDiagnosticCount(await AnalyzeFeaturesAsync(code), DiagnosticIds.CrossSlice, 1);
        }

        [Fact]
        public async Task UsingCoreNamespace_InFeaturesAssembly_ReportsAIF004()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeFeaturesAsync(ForbiddenLayerProbeSource);

            // 显式论证条数：using 指令一处 + 字段类型使用点一处，共 2 处引用点；AIF004 不按切片身份去重。
            AssertDiagnosticCount(diagnostics, DiagnosticIds.ForbiddenLayerReference, 2);
            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 1);
        }

        [Theory]
        [InlineData("AIFramework.Core")]
        [InlineData("AIFramework.Kernel.Turn")]
        [InlineData("AIFramework.Kernel.Realtime")]
        [InlineData("AIFramework.Adapters.Unity")]
        public async Task EveryForbiddenLayerNamespace_InFeaturesAssembly_ReportsAIF004(string forbiddenNamespaceName)
        {
            // 源码里只有一处全限定类型引用（没有 using），所以每条规则恰好 1 条诊断。
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeFeaturesAsync(
                BuildForbiddenLayerProbeSource(forbiddenNamespaceName));

            AssertDiagnosticCount(diagnostics, DiagnosticIds.ForbiddenLayerReference, 1);
            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 1);
        }

        [Theory]
        [InlineData(ForeignAssemblyName)]
        [InlineData("AIFramework.Adapters.Console")]
        public async Task CrossSliceAndLayerRules_AreSilent_OutsideFeaturesAssembly(string assemblyName)
        {
            var compilation = TestCompilation.Create(assemblyName, CrossSliceAndLayerProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new FeaturesLayoutAnalyzer());

            Assert.True(
                diagnostics.Length == 0,
                "AIF001 / AIF004 只对 " + FeaturesAssemblyName + " 生效，" + assemblyName
                + " 不应产生任何诊断。实际：" + Environment.NewLine + Describe(diagnostics));
        }

        [Fact]
        public async Task CrossSliceAndLayerFixture_ReallyViolates_WhenCompiledAsFeatures()
        {
            // 门禁对照：同一份夹具在 Features 程序集名下必须同时触发 AIF001 与 AIF004（含一条越权命名空间声明），
            // 否则上面「门禁关闭 → 0 诊断」的用例会退化成无意义的假绿。
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeFeaturesAsync(CrossSliceAndLayerProbeSource);

            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 3);
            AssertDiagnosticCount(diagnostics, DiagnosticIds.ForbiddenLayerReference, 2);
        }

        [Fact]
        public async Task EngineNamespace_InPureLogicAssembly_ReportsAIF002()
        {
            var compilation = TestCompilation.Create(ContractsAssemblyName, EngineReferenceProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());

            // 显式论证条数：using UnityEngine 一处 + MonoBehaviour 字段类型一处。
            AssertDiagnosticCount(diagnostics, DiagnosticIds.EngineReference, 2);
        }

        [Fact]
        public async Task EngineNamespace_OutsidePureLogicWhitelist_ReportsNothing()
        {
            var compilation = TestCompilation.Create(ForeignAssemblyName, EngineReferenceProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());

            Assert.True(
                diagnostics.Length == 0,
                "AIF002 只对纯逻辑程序集白名单生效，" + ForeignAssemblyName + " 不应产生任何诊断。实际："
                + Environment.NewLine + Describe(diagnostics));
        }

        [Fact]
        public async Task DateTimeNow_InRealtimeKernel_ReportsAIF003()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeRealtimeAsync(DateTimeNowProbeSource);

            // 属性引用只有一个属性访问操作，恰好 1 条；多于 1 条意味着语法节点分支重复报点。
            AssertDiagnosticCount(diagnostics, DiagnosticIds.NonDeterministicApi, 1);
        }

        [Fact]
        public async Task UnseededRandom_InRealtimeKernel_ReportsAIF003()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeRealtimeAsync(UnseededRandomProbeSource);

            AssertDiagnosticCount(diagnostics, DiagnosticIds.NonDeterministicApi, 1);
        }

        [Theory]
        [InlineData("System.DateTime.Now", "")]
        [InlineData("Now", "using static System.DateTime;")]
        [InlineData("System.DateTime.UtcNow", "")]
        [InlineData("UtcNow", "using static System.DateTime;")]
        [InlineData("System.DateTime.Today", "")]
        [InlineData("Today", "using static System.DateTime;")]
        [InlineData("System.DateTimeOffset.Now", "")]
        [InlineData("Now", "using static System.DateTimeOffset;")]
        [InlineData("System.DateTimeOffset.UtcNow", "")]
        [InlineData("UtcNow", "using static System.DateTimeOffset;")]
        [InlineData("System.Environment.TickCount", "")]
        [InlineData("TickCount", "using static System.Environment;")]
        [InlineData("System.Environment.TickCount64", "")]
        [InlineData("TickCount64", "using static System.Environment;")]
        [InlineData("System.Random.Shared", "")]
        [InlineData("Shared", "using static System.Random;")]
        [InlineData("new System.Random()", "")]
        [InlineData("new Random()", "using System;")]
        [InlineData("System.Guid.NewGuid()", "")]
        [InlineData("NewGuid()", "using static System.Guid;")]
        [InlineData("System.Diagnostics.Stopwatch.StartNew()", "")]
        [InlineData("StartNew()", "using static System.Diagnostics.Stopwatch;")]
        [InlineData("System.Diagnostics.Stopwatch.GetTimestamp()", "")]
        [InlineData("GetTimestamp()", "using static System.Diagnostics.Stopwatch;")]
        public async Task NonDeterministicApis_InQualifiedAndUsingStaticForms_ReportExactAIF003(
            string expression,
            string usingDirective)
        {
            string source = $@"
namespace KernelProbe
{{
    {usingDirective}

    public static class Probe
    {{
        public static object Access() => {expression};
    }}
}}
";
            var compilation = TestCompilation.Create(RealtimeAssemblyName, source);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());

            AssertDiagnosticCount(diagnostics, DiagnosticIds.NonDeterministicApi, 1);
        }

        [Fact]
        public async Task SeededRandomAndDeterministicDateTimeApis_AreNotReported()
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeRealtimeAsync(DeterministicApiProbeSource);

            Assert.True(
                diagnostics.Length == 0,
                "new Random(seed)、DateTime.DaysInMonth、DateTime.MinValue、Math.Max 都属于确定性用法，不应报 AIF003。实际："
                + Environment.NewLine + Describe(diagnostics));
        }

        [Fact]
        public async Task DeterministicAndNameOfUsage_ReportsNoDiagnostics()
        {
            var compilation =
                TestCompilation.Create(RealtimeAssemblyName, AdditionalDeterministicApiProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());

            Assert.True(
                diagnostics.Length == 0,
                "带种子随机、Guid 常量与解析、DateTimeOffset.UnixEpoch、Stopwatch 属性与构造、"
                + "nameof 都不应产生诊断。实际：" + Environment.NewLine + Describe(diagnostics));
        }

        [Fact]
        public async Task SameNamedCustomTypesAndMembers_ReportsNoDiagnostics()
        {
            var compilation =
                TestCompilation.Create(RealtimeAssemblyName, SameNamedCustomTypeProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());

            Assert.True(
                diagnostics.Length == 0,
                "自定义同名类型和同名成员不属于 System 非确定性 API。实际："
                + Environment.NewLine + Describe(diagnostics));
        }

        [Fact]
        public async Task NonDeterministicApi_OutsidePureLogicWhitelist_ReportsNothing()
        {
            var compilation = TestCompilation.Create(ForeignAssemblyName, DateTimeNowProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics =
                await TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());

            Assert.True(
                diagnostics.Length == 0,
                "AIF003 只对纯逻辑程序集白名单生效，" + ForeignAssemblyName + " 不应产生任何诊断。实际："
                + Environment.NewLine + Describe(diagnostics));
        }

        [Fact]
        public async Task CleanFeaturesCode_ProducesNoAnalyzerDiagnostics()
        {
            var compilation = TestCompilation.Create(FeaturesAssemblyName, CleanFeaturesProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            ImmutableArray<Diagnostic> diagnostics = await TestCompilation.GetAnalyzerDiagnosticsAsync(
                compilation,
                new FeaturesLayoutAnalyzer(),
                new PureLogicAnalyzer());

            Assert.True(
                diagnostics.Length == 0,
                "干净切片代码不允许产生任何分析器诊断，实际：" + Environment.NewLine + Describe(diagnostics));
        }

        [Theory]
        [InlineData("build_property.AIFrameworkPureLogic", "true")]
        [InlineData("aiframework.pure_logic", "true")]
        [InlineData("aiframework.pure_logic_assemblies", "GameHub.Gameplay.*")]
        [InlineData("build_property.AIFrameworkPureLogicAssemblies", "Other.Asm;GameHub.Gameplay.Mahjong")]
        public async Task ExternalPureLogicAssembly_ConfiguredViaOptions_ReportsAIF002AndAIF003(
            string optionKey,
            string optionValue)
        {
            const string externalSource = @"
namespace UnityEngine
{
    public sealed class MonoBehaviour { }
}

namespace GameHub.Gameplay.Mahjong
{
    using UnityEngine;

    public static class BadRule
    {
        public static MonoBehaviour? View;
        public static System.DateTime Now() => System.DateTime.Now;
        public static System.Guid NextId() => System.Guid.NewGuid();
    }
}
";
            var compilation = TestCompilation.Create("GameHub.Gameplay.Mahjong", externalSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            var options = new Dictionary<string, string> { [optionKey] = optionValue };
            ImmutableArray<Diagnostic> diagnostics = await TestCompilation.GetAnalyzerDiagnosticsAsync(
                compilation,
                options,
                new PureLogicAnalyzer());

            AssertDiagnosticCount(diagnostics, DiagnosticIds.EngineReference, 2);
            AssertDiagnosticCount(diagnostics, DiagnosticIds.NonDeterministicApi, 2);
        }

        [Fact]
        public async Task ExternalPureLogicPattern_DoesNotTrigger_ForNonMatchingPresentationAssembly()
        {
            var compilation = TestCompilation.Create("GameHub.Presentation.Mahjong", DateTimeNowProbeSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            var options = new Dictionary<string, string>
            {
                ["aiframework.pure_logic_assemblies"] = "GameHub.Gameplay.*"
            };
            ImmutableArray<Diagnostic> diagnostics = await TestCompilation.GetAnalyzerDiagnosticsAsync(
                compilation,
                options,
                new PureLogicAnalyzer());

            Assert.Empty(diagnostics);
        }

        [Fact]
        public async Task ExternalSliceAssembly_ConfiguredViaOptions_ReportsAIF001AndAIF004()
        {
            const string externalSliceSource = @"
namespace AIFramework.Core
{
    public sealed class CqeBus { }
}

namespace MyGame.Features.Shop
{
    using MyGame.Features.Mail;
    using AIFramework.Core;

    public sealed class ShopHandler
    {
        public MailService? Mail;
        public CqeBus? Bus;
    }
}

namespace MyGame.Features.Mail
{
    public sealed class MailService { }
}
";
            var compilation = TestCompilation.Create("MyGame.Features", externalSliceSource);
            TestCompilation.AssertNoCompilerErrors(compilation);

            var options = new Dictionary<string, string>
            {
                ["aiframework.slice_root_namespace"] = "MyGame.Features",
                ["aiframework.slice_assemblies"] = "MyGame.Features"
            };
            ImmutableArray<Diagnostic> diagnostics = await TestCompilation.GetAnalyzerDiagnosticsAsync(
                compilation,
                options,
                new FeaturesLayoutAnalyzer());

            // 跨切片 using + 字段类型 (2) + AIFramework.Core.CqeBus 不在 MyGame.Features.<切片> 中 (1)
            AssertDiagnosticCount(diagnostics, DiagnosticIds.CrossSlice, 3);
            // 越层 using + 字段类型 (2)
            AssertDiagnosticCount(diagnostics, DiagnosticIds.ForbiddenLayerReference, 2);
        }

        private static Task<ImmutableArray<Diagnostic>> AnalyzeFeaturesAsync(string source)
        {
            var compilation = TestCompilation.Create(FeaturesAssemblyName, source);
            TestCompilation.AssertNoCompilerErrors(compilation);
            return TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new FeaturesLayoutAnalyzer());
        }

        private static Task<ImmutableArray<Diagnostic>> AnalyzeRealtimeAsync(string source)
        {
            var compilation = TestCompilation.Create(RealtimeAssemblyName, source);
            TestCompilation.AssertNoCompilerErrors(compilation);
            return TestCompilation.GetAnalyzerDiagnosticsAsync(compilation, new PureLogicAnalyzer());
        }

        private static string BuildForbiddenLayerProbeSource(string forbiddenNamespaceName)
        {
            return string.Join(
                "\n",
                "namespace " + forbiddenNamespaceName,
                "{",
                "    public sealed class ForbiddenMarker",
                "    {",
                "    }",
                "}",
                string.Empty,
                "namespace AIFramework.Features.SliceA",
                "{",
                "    public sealed class Probe",
                "    {",
                "        public " + forbiddenNamespaceName + ".ForbiddenMarker Marker;",
                "    }",
                "}");
        }

        private static void AssertDiagnosticCount(
            ImmutableArray<Diagnostic> diagnostics,
            string expectedId,
            int expectedCount)
        {
            int actualCount = 0;
            foreach (Diagnostic diagnostic in diagnostics)
            {
                if (string.Equals(diagnostic.Id, expectedId, StringComparison.Ordinal))
                {
                    actualCount++;
                }
            }

            Assert.True(
                actualCount == expectedCount,
                "诊断 " + expectedId + " 期望 " + expectedCount + " 条，实际 " + actualCount + " 条。全部诊断："
                + Environment.NewLine + Describe(diagnostics));
        }

        private static string Describe(ImmutableArray<Diagnostic> diagnostics)
        {
            if (diagnostics.Length == 0)
            {
                return "(无诊断)";
            }

            var lines = new List<string>();
            foreach (Diagnostic diagnostic in diagnostics)
            {
                lines.Add(diagnostic.Id + " | " + diagnostic.GetMessage() + " | 行 " + diagnostic.Location.GetLineSpan());
            }

            return string.Join(Environment.NewLine, lines);
        }
    }
}
