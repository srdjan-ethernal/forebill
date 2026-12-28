variable "size" {
  type = string
}

resource "aws_instance" "app" {
  ami           = "ami-12345678"
  instance_type = var.size
}
