using System.Collections.Generic;

namespace Neo.L2.Audit.UnitTests;

/// <summary>
/// Tests for <see cref="AuditReport"/>'s own behaviour — the aggregation rules and the
/// human-readable rendering that operators read. <see cref="ChainAuditor"/> is covered
/// separately; these tests build reports directly so the record's contract holds even for a
/// caller that bypasses the auditor.
/// </summary>
[TestClass]
public class UT_AuditReport
{
    private static AuditFinding Finding(string check, bool passed, ulong batch = 0, string detail = "detail")
        => new() { Check = check, Passed = passed, BatchNumber = batch, Detail = detail };

    private static AuditReport Report(params AuditFinding[] findings) => new()
    {
        ChainId = 1099,
        FirstBatch = 10,
        LastBatch = 20,
        Findings = findings,
    };

    [TestMethod]
    public void Passed_IsFalseForAnEmptyFindingList()
    {
        // Findings.All(...) is vacuously true on an empty list, so the non-empty guard is what
        // stops a hand-built report from looking like a clean audit.
        var report = Report();

        Assert.IsFalse(report.Passed);
    }

    [TestMethod]
    public void Passed_RequiresEveryFindingToPass()
    {
        Assert.IsTrue(Report(Finding("a", true), Finding("b", true)).Passed);
        Assert.IsFalse(Report(Finding("a", true), Finding("b", false)).Passed);
        Assert.IsFalse(Report(Finding("a", false)).Passed);
    }

    [TestMethod]
    public void Summarize_RendersTheHeaderAndEveryFinding()
    {
        var report = Report(
            Finding("continuity", true, 11, "ok"),
            Finding("proof", false, 12, "missing proof"));

        var summary = report.Summarize();
        var lines = summary.Split('\n');

        StringAssert.Contains(lines[0], "chain 1099");
        StringAssert.Contains(lines[0], "batches 10..20");
        StringAssert.Contains(lines[0], "FAILED");
        Assert.AreEqual(3, lines.Length);
        StringAssert.Contains(lines[1], "[ok] continuity: ok");
        StringAssert.Contains(lines[2], "[FAIL] proof: missing proof");
    }

    [TestMethod]
    public void Summarize_MarksAPassingReportAsPassed()
    {
        var summary = Report(Finding("continuity", true)).Summarize();

        StringAssert.Contains(summary, "PASSED");
        Assert.IsFalse(summary.Contains("FAILED"));
    }

    [TestMethod]
    public void Summarize_ReportsAnEmptyRunAsFailedWithAnEmptyBody()
    {
        var summary = Report().Summarize();
        var lines = summary.Split('\n');

        // The body is string.Join over an empty sequence, so the header keeps its trailing
        // newline and the second line is empty. Pinned rather than tidied: changing it would
        // alter the rendering every operator-visible consumer already sees.
        StringAssert.Contains(lines[0], "FAILED");
        Assert.AreEqual(2, lines.Length);
        Assert.AreEqual(string.Empty, lines[1]);
    }

    [TestMethod]
    public void Equals_ComparesFindingsBySequenceNotReference()
    {
        var left = Report(Finding("a", true, 1), Finding("b", false, 2));
        var right = Report(Finding("a", true, 1), Finding("b", false, 2));

        Assert.IsFalse(ReferenceEquals(left.Findings, right.Findings));
        Assert.IsTrue(left.Equals(right));
        Assert.IsTrue(left == right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    [TestMethod]
    public void Equals_DistinguishesDifferentFindingsAndRanges()
    {
        var baseline = Report(Finding("a", true, 1), Finding("b", false, 2));

        Assert.IsFalse(baseline.Equals(Report(Finding("a", true, 1), Finding("b", true, 2))));
        Assert.IsFalse(baseline.Equals(Report(Finding("a", true, 1))));
        Assert.IsFalse(baseline.Equals(baseline with { ChainId = 1100 }));
        Assert.IsFalse(baseline.Equals(baseline with { FirstBatch = 11 }));
        Assert.IsFalse(baseline.Equals(baseline with { LastBatch = 21 }));
        Assert.IsFalse(baseline.Equals(null));
    }

    [TestMethod]
    public void Equals_ShortCircuitsOnTheSameFindingsInstance()
    {
        var findings = new List<AuditFinding> { Finding("a", true) };
        var left = Report(findings.ToArray());
        var right = new AuditReport
        {
            ChainId = left.ChainId,
            FirstBatch = left.FirstBatch,
            LastBatch = left.LastBatch,
            Findings = left.Findings,
        };

        Assert.IsTrue(ReferenceEquals(left.Findings, right.Findings));
        Assert.IsTrue(left.Equals(right));
    }

    [TestMethod]
    public void GetHashCode_AccountsForEveryFinding()
    {
        var baseline = Report(Finding("a", true, 1), Finding("b", false, 2));
        var altered = Report(Finding("a", true, 1), Finding("b", false, 3));

        Assert.AreNotEqual(baseline.GetHashCode(), altered.GetHashCode());
    }
}
