provider "aws" {
  region = "eu-central-1"
}

variable "environment" {
  default = "production"
}

locals {
  tags  = { Environment = var.environment, Owner = "shop" }
  zones = ["eu-central-1a", "eu-central-1b"]
}

# Web servers behind a load balancer
resource "aws_launch_template" "web" {
  name          = "web"
  image_id      = "ami-0123456789abcdef0"
  instance_type = "m5.large"

  block_device_mappings {
    device_name = "/dev/xvda"
    ebs {
      volume_size = 60
      volume_type = "gp2"
    }
  }
}

resource "aws_autoscaling_group" "web" {
  min_size         = 2
  desired_capacity = 2
  max_size         = 4

  launch_template {
    id      = aws_launch_template.web.id
    version = "$Latest"
  }
}

resource "aws_lb" "web" {
  name               = "web"
  load_balancer_type = "application"
  subnets            = ["subnet-a", "subnet-b"]
  tags               = local.tags
}

resource "aws_eip" "nat" {
  count = length(local.zones)
}

resource "aws_nat_gateway" "main" {
  count         = length(local.zones)
  allocation_id = aws_eip.nat[count.index].id
  subnet_id     = "subnet-${local.zones[count.index]}"
}

# Data
resource "aws_db_instance" "orders" {
  engine            = "postgres"
  instance_class    = "db.m5.large"
  allocated_storage = 200
  storage_type      = "gp3"
  multi_az          = false
  tags              = local.tags
}

resource "aws_ebs_volume" "search" {
  availability_zone = local.zones[0]
  size              = 200
  type              = "gp2"
}

resource "aws_s3_bucket" "images" {
  bucket = "shop-images"
  tags   = local.tags
}

# Background work
resource "aws_lambda_function" "resize" {
  function_name = "resize-images"
  runtime       = "python3.13"
  handler       = "main.handler"
  filename      = "resize.zip"
  role          = "arn:aws:iam::123456789012:role/resize"
  memory_size   = 1024
  timeout       = 30
}

resource "aws_cloudwatch_log_group" "app" {
  name = "/shop/app"
}
