# Known usage. Without this, Forebill shows a wide range and says "assumed".
usage "aws_nat_gateway.main" {
  data_gb = [200, 400, 900]
}

budget {
  monthly  = 2500
  increase = 1500
}

deny "no-gpu" {
  type      = "aws_launch_template"
  attribute = "instance_type"
  matches   = "^(p|g)[0-9]"
  message   = "GPU machines need approval from the platform team."
}
