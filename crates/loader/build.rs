#[path = "winres.rs"] mod winres;

fn main() {
   winres::embed(
      winres::Kind::Dll,
      "phoenix.dll",
      "Renux Rust Discord runtime for Discord Phoenix",
      None,
   );
}
