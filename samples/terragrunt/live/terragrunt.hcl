include "root" {
  path = find_in_parent_folders("root.hcl")
}

terraform {
  source = "../modules/app"
}

inputs = {
  size = "m6i.large"
}
