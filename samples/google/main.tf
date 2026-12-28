provider "google" {
  project = "shop"
  region  = "europe-west1"
}

resource "google_compute_instance" "web" {
  name         = "web"
  machine_type = "n2-standard-2"
  zone         = "europe-west1-b"

  boot_disk {
    initialize_params {
      image = "debian-cloud/debian-12"
      size  = 50
      type  = "pd-balanced"
    }
  }

  network_interface {
    network = "default"
    access_config {}
  }
}

resource "google_container_node_pool" "apps" {
  name       = "apps"
  cluster    = "shop"
  location   = "europe-west1"
  node_count = 1

  node_config {
    machine_type = "e2-standard-4"
    disk_size_gb = 100
  }

  autoscaling {
    min_node_count = 1
    max_node_count = 4
  }
}

resource "google_storage_bucket" "images" {
  name     = "shop-images"
  location = "europe-west1"
}
