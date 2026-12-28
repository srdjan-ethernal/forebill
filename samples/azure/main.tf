provider "azurerm" {
  features {}
}

resource "azurerm_resource_group" "shop" {
  name     = "shop-staging"
  location = "West Europe"
}

resource "azurerm_linux_virtual_machine" "web" {
  count               = 2
  name                = "shop-staging-web-${count.index}"
  resource_group_name = azurerm_resource_group.shop.name
  location            = azurerm_resource_group.shop.location
  size                = "Standard_D2s_v3"

  os_disk {
    caching              = "ReadWrite"
    storage_account_type = "Premium_LRS"
    disk_size_gb         = 100
  }
}

resource "azurerm_postgresql_flexible_server" "orders" {
  name       = "shop-staging-orders"
  location   = azurerm_resource_group.shop.location
  sku_name   = "GP_Standard_D2ds_v5"
  storage_mb = 131072
  version    = "16"

  high_availability {
    mode = "ZoneRedundant"
  }
}

resource "azurerm_storage_account" "files" {
  name                     = "shopstagingfiles"
  location                 = azurerm_resource_group.shop.location
  account_tier             = "Standard"
  account_replication_type = "GRS"
}

resource "azurerm_kubernetes_cluster" "apps" {
  name     = "shop-staging"
  location = azurerm_resource_group.shop.location
  sku_tier = "Standard"

  default_node_pool {
    name       = "default"
    vm_size    = "Standard_D4s_v5"
    node_count = 3
  }
}

resource "azurerm_service_plan" "admin" {
  name     = "shop-staging-admin"
  location = azurerm_resource_group.shop.location
  os_type  = "Linux"
  sku_name = "P1v2"
}
