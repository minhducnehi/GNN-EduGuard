using System.Reflection;
using System.Text.Json;
using GNN_EduGuard.Models.ViewModels;
using GNN_EduGuard.Services;

static DashboardViewModel Read(string json)
{
    using var document = JsonDocument.Parse(json);
    var model = new DashboardViewModel();
    typeof(GnnAiClientService).GetMethod("ApplyBenchmarkJson", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, [model, document.RootElement]);
    return model;
}
static void Check(bool passed, string name)
{
    if (!passed) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
var valid = Read("""
{"Random Forest":{"f1_macro":0.7,"auc_roc":0.8,"recall_risk":0.6},
 "HGT (HeteroGNN)":{"f1_macro":0.75,"auc_roc":0.81,"recall_risk":0.65,"ece":0.03,"temperature":0.9},
 "HGT + LSTM (Temporal)":{"auc_roc":0.99}}
""");
Check(valid.HasBenchmarkMetrics && valid.GnnMetrics.AucRoc == 0.81, "HGT metrics never borrow the higher AUC from another model");
Check(valid.HasCalibrationMetrics && valid.CalibrationEce == 0.03, "only recorded calibration values are shown");
var empty = Read("{}");
Check(!empty.HasBenchmarkMetrics && empty.GnnMetrics.AucRoc == 0 && !empty.HasCalibrationMetrics,
    "missing reports do not fabricate benchmark or calibration values");
var invalid = Read("""
{"Random Forest":{"f1_macro":0.7,"auc_roc":0.8,"recall_risk":0.6},
 "HGT (HeteroGNN)":{"f1_macro":"missing","auc_roc":0.9,"recall_risk":0.7}}
""");
Check(!invalid.HasBenchmarkMetrics, "malformed metrics are unavailable instead of defaulted or crashing");
var partial = Read("""
{"Random Forest":{"f1_macro":0.7,"auc_roc":0.8,"recall_risk":0.6},
 "HGT (HeteroGNN)":{"f1_macro":0.8,"auc_roc":0.9}}
""");
Check(!partial.HasBenchmarkMetrics, "incomplete reports are not presented as a complete evaluation");
