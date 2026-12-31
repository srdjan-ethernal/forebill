using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class GoogleImproveTests
{
    static List<Fix> Find(Dictionary<string, string> files) => Fixes.Improve(Estimator.Run(Source.Load(files)), null, files);
    const string Shop = """
        provider "google" {
          project = "shop"
          region  = "europe-west1"
        }
        resource "google_sql_database_instance" "orders" {
          name             = "orders"
          database_version = "POSTGRES_16"

          settings {
            tier            = "db-custom-2-8192"
            disk_autoresize = false
          }
        }
        resource "google_storage_bucket" "images" {
          name     = "shop-images"
          location = "europe-west1"
        }
        resource "google_compute_firewall" "ssh" {
          name          = "ssh"
          network       = "main"
          source_ranges = ["0.0.0.0/0"]
          allow {
            protocol = "tcp"
            ports    = ["22", "443"]
          }
        }
        resource "google_compute_firewall" "web" {
          name          = "web"
          network       = "main"
          source_ranges = ["0.0.0.0/0"]
          allow {
            protocol = "tcp"
            ports    = ["80", "443"]
          }
        }
        resource "google_compute_subnetwork" "apps" {
          name          = "apps"
          network       = "main"
          ip_cidr_range = "10.0.0.0/20"
        }
        resource "google_compute_backend_service" "web" {
          name       = "web"
          enable_cdn = true
        }
        resource "google_compute_instance_template" "web" {
          machine_type = "e2-standard-2"
          disk {
            source_image = "debian-cloud/debian-12"
          }
        }
        resource "google_compute_instance_group_manager" "web" {
          name               = "web"
          base_instance_name = "web"
          zone               = "europe-west1-b"
          target_size        = 2
          version {
            instance_template = google_compute_instance_template.web.id
          }
        }
        """;

    [Fact]
    public void Google_changes_can_be_read_again_and_are_not_offered_twice()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Shop.ReplaceLineEndings("\n") }; var first = Find(files); var ready = first.Where(f => f.Edits.Count > 0).ToList();
        Assert.Equal(["access-logs", "alarm", "alarm", "compression", "dashboard", "database-backup", "database-growth", "file-versions", "network-logs", "private-path", "public-files", "scaling-policy"], ready.Select(f => f.Check).Order());
        Assert.Equal("google_compute_firewall.ssh", Assert.Single(first, f => f.Check == "open-port").Address);
        var next = Fixes.Rewrite(files, ready); var project = Source.Load(next); Assert.Empty(project.Diagnostics); Assert.Empty(Find(next).Where(f => f.Edits.Count > 0).Select(f => f.Id));
        Assert.Contains("  settings {\n    disk_autoresize = true".Replace("disk_autoresize = true", "backup_configuration {\n      enabled = true\n    }"), next["main.tf"]);
        Assert.Equal(Estimator.Run(Source.Load(files)).NotPriced.Count(), Estimator.Run(project).NotPriced.Count());
    }

    [Fact]
    public void Google_dashboard_shows_the_parts_that_matter()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Shop }; var board = Find(files).Single(f => f.Check == "dashboard"); string text = board.Edits[0].New;
        Assert.Contains("google_monitoring_dashboard", text); Assert.Contains("${google_sql_database_instance.orders.project}:${google_sql_database_instance.orders.name}", text); Assert.Contains("cloudsql.googleapis.com/database/disk/utilization", text);
        Assert.DoesNotContain(Find(new() { ["main.tf"] = Shop + "\nresource \"google_monitoring_dashboard\" \"mine\" {\n  dashboard_json = \"{}\"\n}\n" }), f => f.Check == "dashboard");
    }

    [Fact]
    public void A_bucket_that_is_public_on_purpose_stays_public()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Shop + "\nresource \"google_storage_bucket_iam_member\" \"all\" {\n  bucket = \"shop-images\"\n  role   = \"roles/storage.objectViewer\"\n  member = \"allUsers\"\n}\n" };
        Assert.DoesNotContain(Find(files), f => f.Check == "public-files");
    }
}
