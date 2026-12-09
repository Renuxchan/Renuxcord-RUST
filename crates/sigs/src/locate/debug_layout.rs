//! Field offsets and enum discriminants from Discord's derived `Debug` impls,
//! for types it no longer serializes.
//!
//! The rustc that built 2.0.101081 joins a derived impl's names into one
//! space-separated `&str`: a struct's own name and then its fields', passed
//! with each field's address and `Debug` vtable in declaration order (the last
//! field's address by reference), and a fieldless enum's variants, with a
//! table of where each name starts indexed by discriminant. Types Discord
//! never formats have no such names, so lookups fail closed.

use std::collections::HashMap;

use crate::{
   Found,
   index::{
      Func,
      Index,
      Isa,
      Op,
      Step,
      Value,
      flow::{
         self,
         Regs,
         Val,
      },
      op,
   },
   locate::{
      ARG,
      seeded_steps,
   },
};

/// A struct field as its `Debug` impl passes it.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Field {
   pub name:   String,
   pub offset: usize,
   /// The `fmt` in the field's `Debug` vtable.
   pub fmt:    usize,
}

/// The fields of struct `name`, in declaration order, from every impl that
/// formats it. Codegen units keep copies of one impl, which must agree.
pub fn fields(ix: &Index<'_>, name: &str) -> Found<Vec<Field>> {
   let mut prefix = name.as_bytes().to_vec();
   prefix.push(b' ');
   let mut found = Vec::<Vec<Field>>::new();
   for hit in ix.text(&prefix) {
      for func in ix.loaders(hit..hit + 1) {
         found.extend(decode(ix, &func, hit));
      }
   }
   let layout = |fields: &[Field]| {
      fields
         .iter()
         .map(|field| (field.name.clone(), field.offset))
         .collect::<Vec<_>>()
   };
   let first = found
      .first()
      .ok_or_else(|| format!("no Debug impl names the fields of {name}"))?;
   if found.iter().any(|other| layout(other) != layout(first)) {
      return Err(format!("the Debug impls of {name} disagree"));
   }
   Ok(first.clone())
}

/// Field `name` of `fields`.
pub fn field<'a>(fields: &'a [Field], name: &str) -> Found<&'a Field> {
   fields
      .iter()
      .find(|field| field.name == name)
      .ok_or_else(|| format!("no field {name}"))
}

/// What an impl's frame holds: entry `sp`-relative slots and what was last
/// stored to each.
type Frame = HashMap<isize, Val>;

/// Whether the impl `func` formats a struct through the joined names at
/// `names_at`, as the fields that call passes.
fn decode(ix: &Index<'_>, func: &Func<'_>, names_at: usize) -> Option<Vec<Field>> {
   let isa = ix.isa;
   let (regs, frame) = formatter_call(ix, func, names_at)?;
   let Val::Imm(len) = regs[usize::from(isa.arg(2)?)] else {
      return None;
   };
   let text = ix.image.read(names_at, usize::try_from(len).ok()?)?;
   let mut words = std::str::from_utf8(text).ok()?.split(' ');
   words.next()?;
   let words = words.collect::<Vec<&str>>();
   let pairs = pairs(isa, &regs, &frame, words.len())?;
   let width = ix.image.pointer_width;
   let mut through = None;
   let mut fields = Vec::with_capacity(words.len());
   for (name, (value, vtable)) in words.into_iter().zip(pairs) {
      let value = match value {
         Val::Stack(at) if at < ARG / 2 => *frame.get(&at)?,
         value => value,
      };
      // Behind `&&Self` each field hangs off the struct pointer the impl
      // loads first; behind `&Self`, off its argument.
      let (deref, offset) = match value {
         Val::Spilled { slot: ARG, bias } => (true, bias),
         Val::Stack(at) if at >= ARG / 2 => (false, at - ARG),
         _ => return None,
      };
      if *through.get_or_insert(deref) != deref {
         return None;
      }
      let Val::Addr(vtable) = vtable else {
         return None;
      };
      let fmt = ix.image.read_usize(vtable + 3 * width)?;
      if !ix.image.is_code(fmt) {
         return None;
      }
      fields.push(Field {
         name: name.to_owned(),
         offset: usize::try_from(offset).ok()?,
         fmt,
      });
   }
   Some(fields)
}

/// The registers at the call `func` passes the names at `names_at` in its
/// second argument, with its first argument seeded, and the frame then.
fn formatter_call(ix: &Index<'_>, func: &Func<'_>, names_at: usize) -> Option<(Regs, Frame)> {
   let isa = ix.isa;
   let (this, names) = (isa.arg(0)?, isa.arg(1)?);
   let steps = seeded_steps(ix, func.flat_steps(), &[(this, 0)]);
   let mut frame = Frame::new();
   let mut call = None;
   flow::walk(isa, &steps, |_, step, regs| {
      if call.is_some() {
         return;
      }
      if let Op::Store {
         value,
         base,
         offset,
         size: 8,
      } = step.op
         && let Val::Stack(at) = regs[usize::from(base)]
         && at < ARG / 2
      {
         let stored = match value {
            Value::Reg(reg) => regs[usize::from(reg)],
            Value::Imm(imm) => Val::Imm(imm),
         };
         frame.insert(at + offset, stored);
      }
      if leaves(func, step) && regs[usize::from(names)] == Val::Addr(names_at) {
         call = Some(*regs);
      }
   });
   Some((call?, frame))
}

/// The `(address, vtable)` of each of `count` fields the call passes. More
/// than five go as one array of `&dyn Debug` and its length, fewer as an
/// argument pair each.
fn pairs(isa: Isa, regs: &Regs, frame: &Frame, count: usize) -> Option<Vec<(Val, Val)>> {
   let Val::Stack(sp) = regs[usize::from(isa.sp())] else {
      return None;
   };
   let in_registers = (0..).take_while(|&n| isa.arg(n).is_some()).count();
   // Win64 callers reserve 32 bytes under the stack arguments.
   let shadow = if isa == (Isa::X86_64 { win64: true }) { 0x20 } else { 0 };
   let arg = |n: usize| -> Option<Val> {
      match isa.arg(n) {
         Some(reg) => Some(regs[usize::from(reg)]),
         None => {
            let slot = isize::try_from(8 * (n - in_registers)).ok()?;
            frame.get(&(sp + shadow + slot)).copied()
         },
      }
   };
   match (arg(3)?, arg(4)?) {
      (Val::Stack(array), Val::Imm(listed))
         if array < ARG / 2 && u64::try_from(count).ok() == Some(listed) =>
      {
         (0..count)
            .map(|index| {
               let at = array + isize::try_from(16 * index).ok()?;
               Some((*frame.get(&at)?, *frame.get(&(at + 8))?))
            })
            .collect()
      },
      _ => {
         (0..count)
            .map(|index| Some((arg(3 + 2 * index)?, arg(4 + 2 * index)?)))
            .collect()
      },
   }
}

/// A call, or a jump out of `func`, which is a tail call.
fn leaves(func: &Func<'_>, step: &Step) -> bool {
   flow::calls(step)
      || matches!(step.op, Op::Jump(target) if !(func.start..func.end).contains(&target))
}

/// The steps of the vtable `fmt` at `at` through its first return or jump.
/// A leaf `fmt` only vtables point to has no unwind entry and no caller, so
/// the index bounds none of them.
fn entry(ix: &Index<'_>, at: usize) -> Vec<Step> {
   const MOST: usize = 32;
   let Some(segment) = ix
      .image
      .segments
      .iter()
      .find(|segment| segment.executable && segment.contains(at))
   else {
      return Vec::new();
   };
   let end = (segment.addr + segment.bytes.len()).min(at + MOST * 16);
   let mut steps = op::decode_head(ix.image, ix.isa, at, end, MOST);
   if let Some(last) = steps.iter().position(leaves_entry) {
      steps.truncate(last + 1);
   }
   steps
}

/// A call, return or jump, which ends what [`entry`] reads of a `fmt`.
fn leaves_entry(step: &Step) -> bool {
   flow::calls(step) || matches!(step.op, Op::Jump(_) | Op::Ret)
}

/// The discriminant of variant `name`, spelled as serde's `snake_case` spells
/// it, of the one-byte fieldless enum whose `Debug::fmt` is `fmt`.
///
/// The impl loads the discriminant byte, indexes a table of name starts with
/// it and passes the joined names and their length on.
pub fn discriminant(ix: &Index<'_>, fmt: usize, name: &str) -> Found<u8> {
   let isa = ix.isa;
   let (this, names, len) = (
      isa.arg(0).ok_or("no argument registers")?,
      isa.arg(1).ok_or("no argument registers")?,
      isa.arg(2).ok_or("no argument registers")?,
   );
   let steps = entry(ix, fmt);
   let mut byte = false;
   flow::follow(isa, &steps, this, |step, holds| {
      byte |= matches!(step.op, Op::Load { base, offset: 0, size: 1, .. } if holds(base));
   });
   if !byte {
      return Err(format!("enum fmt {fmt:#x} does not read a byte"));
   }
   let mut addrs = Vec::new();
   let mut entry = None;
   let mut call = None;
   flow::walk(isa, &steps, |_, step, regs| {
      match step.op {
         Op::Addr { target, .. } => addrs.push(target),
         Op::LoadIndexed { size, .. } => entry = entry.or(Some(size)),
         _ => {},
      }
      if call.is_none()
         && leaves_entry(step)
         && let (Val::Addr(at), Val::Imm(bytes)) = (regs[usize::from(names)], regs[usize::from(len)])
      {
         call = Some((at, bytes));
      }
   });
   let (names_at, bytes) = call.ok_or_else(|| format!("enum fmt {fmt:#x} passes no names"))?;
   addrs.retain(|&at| at != names_at);
   addrs.dedup();
   let (&[table], Some(entry @ (1 | 2))) = (addrs.as_slice(), entry) else {
      return Err(format!("enum fmt {fmt:#x} has no name table"));
   };
   let text = usize::try_from(bytes)
      .ok()
      .and_then(|bytes| ix.image.read(names_at, bytes))
      .and_then(|text| std::str::from_utf8(text).ok())
      .ok_or("enum names are unreadable")?;
   let mut starts = Vec::new();
   let mut at = 0;
   for word in text.split(' ') {
      starts.push((at, word));
      at += word.len() + 1;
   }
   let entry = usize::from(entry);
   let named = (0..starts.len())
      .map(|discriminant| {
         let raw = ix.image.read(table + discriminant * entry, entry)?;
         let start = raw
            .iter()
            .rev()
            .fold(0, |start, &byte| start << 8 | usize::from(byte));
         starts.iter().find(|&&(at, _)| at == start).map(|&(_, word)| word)
      })
      .collect::<Option<Vec<&str>>>()
      .ok_or("enum name table does not index the names")?;
   // Each discriminant names a different variant: the table is the whole map.
   let mut distinct = named.clone();
   distinct.sort_unstable();
   distinct.dedup();
   if distinct.len() != named.len() {
      return Err("enum name table repeats a variant".to_owned());
   }
   let found = named
      .iter()
      .position(|word| snake(word) == name)
      .ok_or_else(|| format!("no enum variant {name} in {text:?}"))?;
   u8::try_from(found).map_err(|_| format!("variant {name} is past a byte"))
}

/// `EmbedThumbnail` as serde's `snake_case` names it, `embed_thumbnail`.
fn snake(camel: &str) -> String {
   let mut out = String::with_capacity(camel.len() + 4);
   for (at, ch) in camel.char_indices() {
      if ch.is_ascii_uppercase() && at > 0 {
         out.push('_');
      }
      out.push(ch.to_ascii_lowercase());
   }
   out
}

/// Whether `fmt` formats a `String { cap, ptr, len }`: it reads the pointer
/// and length 8 and 16 bytes into its argument and leaves for `str`'s.
pub fn formats_string(ix: &Index<'_>, fmt: usize) -> bool {
   let Some(this) = ix.isa.arg(0) else {
      return false;
   };
   let steps = entry(ix, fmt);
   let (mut ptr, mut len, mut left) = (false, false, false);
   flow::follow(ix.isa, &steps, this, |step, holds| {
      if left {
         return;
      }
      match step.op {
         Op::Load {
            base,
            offset: 8,
            size: 8,
            ..
         } if holds(base) => ptr = true,
         Op::Load {
            base,
            offset: 16,
            size: 8,
            ..
         } if holds(base) => len = true,
         Op::LoadPair {
            base,
            offset: 8,
            size: 8,
            ..
         } if holds(base) => (ptr, len) = (true, true),
         _ => {},
      }
      left = leaves_entry(step);
   });
   ptr && len
}

/// The `(size, value)` an `Option`'s `fmt` compares its first word with to
/// tell `None` (or `Some`) apart.
pub fn first_compare(ix: &Index<'_>, fmt: usize) -> Option<(u8, u64)> {
   let this = ix.isa.arg(0)?;
   let mut found = None;
   flow::follow(ix.isa, &entry(ix, fmt), this, |step, holds| {
      if let Op::CmpMem {
         base,
         offset: 0,
         size,
         value,
      } = step.op
         && holds(base)
      {
         found.get_or_insert((size, value));
      }
   });
   found
}

#[cfg(test)]
mod tests {
   use super::snake;

   #[test]
   fn variants_read_as_serde_names_them() {
      assert_eq!(snake("Image"), "image");
      assert_eq!(snake("EmbedThumbnail"), "embed_thumbnail");
      assert_eq!(snake("Emoji"), "emoji");
   }
}
