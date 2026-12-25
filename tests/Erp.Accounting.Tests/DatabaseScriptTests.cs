using System.Reflection;

namespace Erp.Accounting.Tests;

/// <summary>اسکریپت‌های دیتابیس داخل برنامه جاسازی شده‌اند و به ترتیب درست اجرا می‌شوند.</summary>
public class DatabaseScriptTests
{
    [Fact]
    public void Migration_scripts_are_embedded_in_order()
    {
        var assembly = typeof(Erp.Database.DatabaseMigrator).Assembly;
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Erp.Database.Migrations.") && n.EndsWith(".sql")).Order().ToList();
        Assert.Equal(
            ["Erp.Database.Migrations.01_schema.sql", "Erp.Database.Migrations.02_seed_coding.sql", "Erp.Database.Migrations.03_seed_calendar.sql",
             "Erp.Database.Migrations.05_persons_roles.sql", "Erp.Database.Migrations.06_base_data.sql",
             "Erp.Database.Migrations.07_costing.sql", "Erp.Database.Migrations.08_new_coding.sql",
             "Erp.Database.Migrations.09_standard_order.sql", "Erp.Database.Migrations.10_posting_expenses.sql",
             "Erp.Database.Migrations.11_treasury.sql", "Erp.Database.Migrations.12_vat_lines_instruments.sql",
             "Erp.Database.Migrations.13_audit_log.sql", "Erp.Database.Migrations.14_opening.sql", "Erp.Database.Migrations.15_renumber.sql",
             "Erp.Database.Migrations.16_items.sql", "Erp.Database.Migrations.17_purchases_sales.sql",
             "Erp.Database.Migrations.18_stock.sql", "Erp.Database.Migrations.19_stock_costing.sql",
             "Erp.Database.Migrations.20_personnel_payroll.sql", "Erp.Database.Migrations.21_payroll_runs.sql",
             "Erp.Database.Migrations.22_payroll_lists.sql",
             "Erp.Database.Migrations.23_payroll_loans_posting.sql",
             "Erp.Database.Migrations.24_payroll_payments.sql",
             "Erp.Database.Migrations.25_payroll_settlement.sql",
             "Erp.Database.Migrations.26_item_categories.sql",
             "Erp.Database.Migrations.27_production.sql", "Erp.Database.Migrations.28_stock_transfer.sql",
             "Erp.Database.Migrations.29_payroll_templates.sql", "Erp.Database.Migrations.30_absorption.sql",
             "Erp.Database.Migrations.31_production_voucher.sql", "Erp.Database.Migrations.32_trigger_order.sql",
             "Erp.Database.Migrations.33_bom_edit.sql", "Erp.Database.Migrations.34_cost_elements.sql",
             "Erp.Database.Migrations.35_bank_reconciliation_voucher_templates.sql",
             "Erp.Database.Migrations.36_late_invoice_leave_carry.sql",
             "Erp.Database.Migrations.37_user_states.sql", "Erp.Database.Migrations.38_attachments.sql",
             "Erp.Database.Migrations.39_company_profile_reorder.sql", "Erp.Database.Migrations.40_stock_period_lock.sql",
             "Erp.Database.Migrations.41_fund_policy.sql", "Erp.Database.Migrations.42_sales_cycle.sql",
             "Erp.Database.Migrations.43_stock_counts.sql", "Erp.Database.Migrations.44_fixed_assets.sql",
             "Erp.Database.Migrations.45_asset_types.sql", "Erp.Database.Migrations.46_asset_purchase.sql", "Erp.Database.Migrations.47_org_chart.sql", "Erp.Database.Migrations.48_custom_forms.sql",
             "Erp.Database.Migrations.49_processes.sql", "Erp.Database.Migrations.50_work_calendar.sql", "Erp.Database.Migrations.51_reports.sql",
             "Erp.Database.Migrations.52_orders.sql", "Erp.Database.Migrations.53_currency_imports.sql", "Erp.Database.Migrations.54_lots.sql", "Erp.Database.Migrations.55_work_orders.sql",
             "Erp.Database.Migrations.56_budgets.sql", "Erp.Database.Migrations.57_cash_forecast.sql"],
            names);
    }

    [Fact]
    public void Central_scripts_are_embedded_separately()
    {
        var assembly = typeof(Erp.Database.DatabaseMigrator).Assembly;
        var names = assembly.GetManifestResourceNames().Where(n => n.StartsWith("Erp.Database.Central.")).Order().ToList();
        Assert.Equal(["Erp.Database.Central.01_security.sql", "Erp.Database.Central.02_warehouse_scope.sql", "Erp.Database.Central.03_backups.sql"], names);
    }
}
