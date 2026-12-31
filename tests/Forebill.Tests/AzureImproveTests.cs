using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class AzureImproveTests
{
    static List<Fix> Find(Dictionary<string, string> files) => Fixes.Improve(Estimator.Run(Source.Load(files)), null, files);
    const string Shop = """
        provider "azurerm" {
          features {}
        }
        resource "azurerm_resource_group" "rg" {
          name     = "shop"
          location = "West Europe"
        }
        resource "azurerm_log_analytics_workspace" "logs" {
          name                = "logs"
          resource_group_name = azurerm_resource_group.rg.name
          location            = "West Europe"
        }
        resource "azurerm_postgresql_flexible_server" "orders" {
          name                = "orders"
          resource_group_name = azurerm_resource_group.rg.name
          location            = "West Europe"
          sku_name            = "GP_Standard_D2ds_v5"
          storage_mb          = 131072
        }
        resource "azurerm_service_plan" "web" {
          name                = "web"
          resource_group_name = azurerm_resource_group.rg.name
          location            = "West Europe"
          os_type             = "Linux"
          sku_name            = "P1v3"
        }
        resource "azurerm_linux_web_app" "shop" {
          name                = "shop"
          resource_group_name = azurerm_resource_group.rg.name
          location            = "West Europe"
          service_plan_id     = azurerm_service_plan.web.id
          site_config {
          }
        }
        resource "azurerm_storage_account" "files" {
          name                     = "shopfiles"
          resource_group_name      = azurerm_resource_group.rg.name
          location                 = "West Europe"
          account_tier             = "Standard"
          account_replication_type = "LRS"
        }
        resource "azurerm_redis_cache" "cache" {
          name                 = "cache"
          resource_group_name  = azurerm_resource_group.rg.name
          location             = "West Europe"
          capacity             = 1
          family               = "C"
          sku_name             = "Standard"
          non_ssl_port_enabled = true
        }
        resource "azurerm_network_security_group" "nsg" {
          name = "nsg"
          security_rule {
            name                       = "ssh"
            direction                  = "Inbound"
            access                     = "Allow"
            protocol                   = "Tcp"
            destination_port_range     = "20-25"
            source_address_prefix      = "*"
          }
          security_rule {
            name                       = "web"
            direction                  = "Inbound"
            access                     = "Allow"
            protocol                   = "Tcp"
            destination_port_range     = "443"
            source_address_prefix      = "*"
          }
        }
        """;

    [Fact]
    public void Azure_changes_can_be_read_again_and_are_not_offered_twice()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Shop.ReplaceLineEndings("\n") }; var first = Find(files); var ready = first.Where(f => f.Edits.Count > 0).ToList();
        foreach (var check in new[] { "database-growth", "database-standby", "database-logs", "alarm", "scaling-policy", "plain-http", "http2", "old-tls", "public-files", "file-versions", "dashboard" }) Assert.Contains(ready, f => f.Check == check);
        Assert.Single(first, f => f.Check == "open-port"); Assert.Equal(3, ready.Count(f => f.Check == "alarm")); Assert.True(ready.Single(f => f.Check == "database-standby").Saving.Expected < 0);
        var next = Fixes.Rewrite(files, ready); var project = Source.Load(next); Assert.Empty(project.Diagnostics); Assert.Empty(Find(next).Where(f => f.Edits.Count > 0).Select(f => f.Id));
        Assert.Equal(Estimator.Run(Source.Load(files)).NotPriced.Count(), Estimator.Run(project).NotPriced.Count());
    }

    [Fact]
    public void Azure_dashboard_shows_the_parts_that_matter()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Shop }; var board = Find(files).Single(f => f.Check == "dashboard"); string text = board.Edits[0].New;
        foreach (var part in new[] { "azurerm_portal_dashboard", "azurerm_postgresql_flexible_server.orders.id", "azurerm_linux_web_app.shop.id", "azurerm_redis_cache.cache.id", "storage_percent", "Http5xx" }) Assert.Contains(part, text);
        Assert.Equal(0m, board.Saving.Expected); Assert.DoesNotContain(Find(new() { ["main.tf"] = Shop + "\nresource \"azurerm_portal_dashboard\" \"mine\" {\n  name = \"m\"\n}\n" }), f => f.Check == "dashboard");
    }

    [Fact]
    public void Azure_settings_that_would_break_something_are_left_alone()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Shop.Replace("GP_Standard_D2ds_v5", "B_Standard_B2s") + "\nresource \"azurerm_storage_container\" \"c\" {\n  name = \"c\"\n  container_access_type = \"blob\"\n}\n" }; var all = Find(files);
        Assert.Empty(all.Single(f => f.Check == "database-standby").Edits); Assert.DoesNotContain(all, f => f.Check == "public-files");
    }
}
