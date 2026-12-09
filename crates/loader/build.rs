#[path = "winres.rs"] mod winres;

fn main() {
   winres::embed(
      winres::Kind::Dll,
      "phoenix.dll",
      "Renuxcord RUST runtime for Discord Phoenix",
      None,
   );
}
