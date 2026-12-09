use std::cell::RefCell;

use renuxcord::plugin::{
   log::{
      Level,
      write,
   },
   tweaks::{
      Held,
      take,
   },
};
use renuxcord_sdk::Tweak;

thread_local! {
   static HELD: RefCell<Option<Held>> = const { RefCell::new(None) };
}

struct CtrlEnterSend;

#[renuxcord_sdk::plugin(
   platform: "desktop",
   grants: [],
   description: "Enter starts a new line and Ctrl+Enter sends (Desktop)",
   version: "0.1.0",
   author: "Renuxcord RUST",
)]
impl Plugin for CtrlEnterSend {
   async fn init() -> Result<(), String> {
      match take(Tweak::CtrlEnterSend.name()) {
         Ok(held) => HELD.set(Some(held)),
         Err(err) => {
            write(
               Level::Warn,
               &format!("Enter still sends here: {}", err.name()),
            )
         },
      }
      Ok(())
   }
}
