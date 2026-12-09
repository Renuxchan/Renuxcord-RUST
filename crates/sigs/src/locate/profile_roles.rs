//! The profile popout's role list, which the `expand-profile-roles` tweak
//! draws whole.

use std::collections::HashMap;

use iced_x86::Mnemonic;
use phoenix_hook::arm64::Insn;

use crate::{
   Found,
   index::{
      Func,
      Index,
      Isa,
      Native,
      Op,
      Reg,
      Step,
      Value,
      flow,
   },
   locate::{
      CodePatch,
      arm64_b,
      one_decoded,
   },
};

/// The most steps between a value and its use here. The button's branch is 3
/// steps before the second read on Windows, 1 on Linux x86-64 and 4 on macOS,
/// and Linux arm64 moves the offset 4 steps before its read.
const NEAR: usize = 6;

/// Two patches that draw every role and leave out the toggle under them.
///
/// The builder reads the popout's expanded byte twice. The first read flips
/// it into a collapsed flag, which the first patch holds at the byte itself,
/// 0 while no toggle can set it. The second read sits past a branch that
/// skips the "View All Roles" button when every role fits, which the second
/// patch always takes. Builds that split the role list are patched in their
/// truncation helper instead ([`split_truncation`]).
pub fn expand_roles(ix: &Index<'_>) -> Found<[CodePatch; 2]> {
   let func = ix.literal(b"Collapse Roles").one("profile roles")?;
   expanded_byte(ix, &func)
      .or_else(|byte| split_truncation(ix, &func).map_err(|split| format!("{byte}; {split}")))
}

/// The patches where the builder loading the toggle's label reads the
/// expanded byte itself.
fn expanded_byte(ix: &Index<'_>, func: &Func<'_>) -> Found<[CodePatch; 2]> {
   // macOS 2.0.100825 saves registers and probes the stack through outlined
   // stubs, which a plain call would clobber the first argument across.
   let steps = func.flat_steps();
   let bases = arg_bases(ix, &steps);
   let reads = steps
      .iter()
      .enumerate()
      .filter_map(|(at, step)| {
         byte_read(ix, &steps, at, step, bases[at]).map(|offset| (at, offset))
      })
      .collect::<Vec<_>>();
   let mut twice = reads
      .iter()
      .map(|&(_, offset)| offset)
      .filter(|&offset| reads.iter().filter(|&&(_, other)| other == offset).count() == 2)
      .collect::<Vec<_>>();
   twice.sort_unstable();
   twice.dedup();
   // Windows since 2.0.3 reads other popout bytes twice too, so the
   // expanded byte is the one both patches decode at.
   one_decoded("profile roles expanded byte", twice, |expanded| {
      patches(ix, &steps, &reads, expanded)
   })
}

/// How many callers up from the toggle's label the popout sits: the roles
/// section, the role list, then the popout's card body.
const SPLIT_DEPTH: usize = 3;
/// More callers than this at one level means the walk left the role list.
const SPLIT_FANOUT: usize = 8;
/// The truncation helper is a few dozen instructions.
const HELPER_MOST: usize = 0x200;

/// Two patches for a build that splits the role list, as Windows 2.0.101081
/// does: the toggle's label moves into a function taking the expanded state,
/// and the popout passes its expanded byte to a helper working out how many
/// roles show before the list is built.
///
/// The helper copies the role count, takes the most that fit from it into the
/// hidden count (whose `setne` is the collapsed flag the old builder flipped)
/// and keeps the count instead of the most only when the byte is set:
///
/// ```text
/// mov hidden, count; sub hidden, most; setne ..; ..; test byte, byte; cmovne most, count
/// ```
///
/// The first patch turns the `cmovne` into a `cmovno`, which a `test` always
/// takes, so every role shows. The second subtracts the count instead of the
/// most, so nothing is hidden: the popout leaves the toggle out and the last
/// role keeps its full width.
fn split_truncation(ix: &Index<'_>, label: &Func<'_>) -> Found<[CodePatch; 2]> {
   if !matches!(ix.isa, Isa::X86_64 { .. }) {
      return Err("a split role list is read on x86-64 only".into());
   }
   let mut level = vec![label.start];
   let mut near = Vec::new();
   for _ in 0..SPLIT_DEPTH {
      let mut up = level
         .iter()
         .filter_map(|&at| ix.func(at).ok())
         .flat_map(|func| func.callers().iter().map(|caller| caller.start).collect::<Vec<_>>())
         .collect::<Vec<_>>();
      up.sort_unstable();
      up.dedup();
      if up.is_empty() || up.len() > SPLIT_FANOUT {
         break;
      }
      near.extend(&up);
      level = up;
   }
   let mut helpers = near
      .iter()
      .filter_map(|&at| ix.func(at).ok())
      .flat_map(|func| func.calls())
      .collect::<Vec<_>>();
   helpers.sort_unstable();
   helpers.dedup();
   let mut found = helpers
      .into_iter()
      .filter_map(|helper| truncation_patches(ix, helper))
      .collect::<Vec<_>>();
   match found.len() {
      1 => Ok(found.remove(0)),
      count => Err(format!("profile roles truncation matched {count} times")),
   }
}

/// [`split_truncation`]'s patches in `helper`, if it is the truncation
/// helper.
fn truncation_patches(ix: &Index<'_>, helper: usize) -> Option<[CodePatch; 2]> {
   use iced_x86::OpKind;
   let func = ix.func(helper).ok().filter(|func| func.size() <= HELPER_MOST)?;
   let steps = func.steps();
   let insn = |step: &Step| {
      let code = ix.image.read(step.at, usize::from(step.len))?;
      Some(iced_x86::Decoder::with_ip(64, code, step.at as u64, 0).decode())
   };
   let reg = |insn: &iced_x86::Instruction, operand: u32| {
      (insn.op_kind(operand) == OpKind::Register).then(|| insn.op_register(operand))
   };
   let gpr64 = |register: iced_x86::Register| {
      register.is_gpr64().then(|| Reg::try_from(register.number()).ok())?
   };
   // `test byte, byte; cmovne most, count`.
   let (cmov, most, count) = steps.windows(2).enumerate().find_map(|(at, pair)| {
      if !matches!(pair[0].native, Native::X86(Mnemonic::Test))
         || !matches!(pair[1].native, Native::X86(Mnemonic::Cmovne))
      {
         return None;
      }
      let test = insn(&pair[0])?;
      let flag = reg(&test, 0)?;
      if reg(&test, 1)? != flag || !flag.is_gpr8() {
         return None;
      }
      let cmov = insn(&pair[1])?;
      Some((at + 1, gpr64(reg(&cmov, 0)?)?, gpr64(reg(&cmov, 1)?)?))
   })?;
   // `mov hidden, count; sub hidden, most; setne ..`, before the `cmovne`.
   let sub = (1..cmov).find(|&at| {
      let (copy, sub, set) = (&steps[at - 1], &steps[at], &steps[at + 1]);
      if !matches!(sub.native, Native::X86(Mnemonic::Sub))
         || !matches!(set.native, Native::X86(Mnemonic::Setne))
      {
         return false;
      }
      let Some(decoded) = insn(sub) else {
         return false;
      };
      let (Some(hidden), Some(from)) = (
         reg(&decoded, 0).and_then(gpr64),
         reg(&decoded, 1).and_then(gpr64),
      ) else {
         return false;
      };
      from == most && copy.op == (Op::Move { dst: hidden, src: count })
   })?;
   let cmov_step = &steps[cmov];
   let opcode = ix
      .image
      .read(cmov_step.at, usize::from(cmov_step.len))?
      .windows(2)
      .position(|pair| pair == [0x0F, 0x45])?;
   let always = CodePatch::at(ix, cmov_step.at + opcode + 1, &[0x41]).ok()?;
   let none_hidden = swap_source(ix, &steps[sub], most, count)?;
   Some([always, none_hidden])
}

/// The ModRM byte of the register `sub` at `step` with its source `from`
/// replaced by `to`, where both sit in the same half of the registers so the
/// REX prefix stays.
fn swap_source(ix: &Index<'_>, step: &Step, from: Reg, to: Reg) -> Option<CodePatch> {
   if from >> 3 != to >> 3 {
      return None;
   }
   let bytes = ix.image.read(step.at, usize::from(step.len))?;
   let opcode = usize::from(matches!(bytes.first(), Some(0x40..=0x4F)));
   let modrm = *bytes.get(opcode + 1)?;
   if modrm >> 6 != 0b11 {
      return None;
   }
   // `sub r/m, r` keeps the source in `reg`, `sub r, r/m` in `rm`.
   let (shift, field) = match bytes.get(opcode)? {
      0x29 => (3, 0x38),
      0x2B => (0, 0x07),
      _ => return None,
   };
   if (modrm & field) >> shift != from & 7 {
      return None;
   }
   let swapped = (modrm & !field) | (to & 7) << shift;
   CodePatch::at(ix, step.at + opcode + 1, &[swapped]).ok()
}

/// Both patches for the byte at `expanded`, read at the two `reads`.
fn patches(
   ix: &Index<'_>,
   steps: &[Step],
   reads: &[(usize, isize)],
   expanded: isize,
) -> Found<[CodePatch; 2]> {
   let [first, second] = reads
      .iter()
      .filter(|&&(_, offset)| offset == expanded)
      .map(|&(at, _)| at)
      .collect::<Vec<_>>()[..]
   else {
      return Err("profile roles expanded byte is not read twice".into());
   };
   let read_at = steps[second].at;
   let guard = steps[second.saturating_sub(NEAR)..second]
      .iter()
      .rfind(|step| matches!(step.op, Op::Branch(target) if target > read_at))
      .ok_or_else(|| format!("no branch skips the roles button before {read_at:#x}"))?;
   Ok([collapsed_off(ix, steps, first)?, always_skip(ix, guard)?])
}

/// The offset of the byte `step` reads off a non-stack base, `base` past the
/// first argument where that is known, or on arm64 the offset the step before
/// moved into the index register.
fn byte_read(
   ix: &Index<'_>,
   steps: &[Step],
   at: usize,
   step: &Step,
   base: Option<isize>,
) -> Option<isize> {
   match (ix.isa, step.op, step.native) {
      (_, Op::Load { offset, size: 1, .. }, _) if base.is_some_and(|base| base + offset > 0) => {
         base.map(|base| base + offset)
      },
      (_, Op::Load { base, offset, size: 1, .. }, _) if base != ix.isa.sp() && offset > 0 => {
         Some(offset)
      },
      (_, _, Native::Arm64(Insn::LoadReg { rm, size: 1, .. })) => {
         match last_write(steps, at, rm)?.op {
            Op::Imm { value, .. } => isize::try_from(value).ok(),
            _ => None,
         }
      },
      _ => None,
   }
}

/// Patches the `xor r8, 1` after the first read at `read` to `xor r8, 0`, the
/// `mov w, #1` that arm64's `bic` after it takes to `mov w, #0`, or arm64's
/// `eor w, w, #1` to `mov w, w`.
fn collapsed_off(ix: &Index<'_>, steps: &[Step], read: usize) -> Found<CodePatch> {
   let mut after = read + 1..steps.len().min(read + 1 + NEAR);
   let at = if ix.isa == Isa::Aarch64 {
      after.find(|&at| {
         matches!(steps[at].native, Native::Arm64(Insn::Bic { .. }))
            || flips_one(steps[at].native).is_some()
      })
   } else {
      after.next()
   }
   .ok_or_else(|| format!("no flip follows the expanded read at {:#x}", steps[read].at))?;
   let flip = &steps[at];
   match flip.native {
      Native::X86(Mnemonic::Xor) => {
         let last = flip.at + usize::from(flip.len) - 1;
         if ix.image.read(last, 1) != Some(&[1][..]) {
            return Err(format!("the collapsed flip at {:#x} is no xor with 1", flip.at));
         }
         CodePatch::at(ix, last, &[0])
      },
      Native::Arm64(insn) if let Some((rd, rn)) = flips_one(Native::Arm64(insn)) => {
         let orr = 0x2A00_03E0 | u32::from(rn) << 16 | u32::from(rd);
         CodePatch::at(ix, flip.at, &orr.to_le_bytes())
      },
      Native::Arm64(Insn::Bic { rn: one, .. }) => {
         let mov = last_write(steps, at, one)
            .filter(|step| {
               matches!((step.native, step.op), (Native::Arm64(Insn::MovZ { .. }), Op::Imm {
                  value: 1,
                  ..
               }))
            })
            .ok_or_else(|| format!("the bic at {:#x} takes no 1", flip.at))?;
         let word = ix
            .image
            .read(mov.at, 4)
            .and_then(|bytes| bytes.try_into().ok())
            .map(u32::from_le_bytes)
            .ok_or_else(|| format!("{:#x} is unmapped", mov.at))?;
         CodePatch::at(ix, mov.at, &(word & !(0xFFFF << 5)).to_le_bytes())
      },
      _ => Err(format!("the collapsed flip at {:#x} is no xor or bic", flip.at)),
   }
}

/// `(rd, rn)` of an arm64 `eor wd, wn, #1`.
const fn flips_one(native: Native) -> Option<(Reg, Reg)> {
   match native {
      Native::Arm64(Insn::Other(word)) if word & 0xFFFF_FC00 == 0x5200_0000 => {
         Some(((word & 0x1F) as Reg, (word >> 5 & 0x1F) as Reg))
      },
      _ => None,
   }
}

/// What [`arg_bases`] knows before a step: each register as an offset past
/// the builder's first argument or as an immediate, and the frame slots
/// holding such offsets.
#[derive(Clone, Default)]
struct Known {
   offsets: [Option<isize>; 32],
   imms:    [Option<u64>; 32],
   slots:   HashMap<(Reg, isize), isize>,
}

impl Known {
   /// Keeps what `other`, reaching the same step on another path, agrees on.
   fn meet(&mut self, other: &Self) {
      for (mine, theirs) in self.offsets.iter_mut().zip(other.offsets) {
         *mine = mine.filter(|&at| Some(at) == theirs);
      }
      for (mine, theirs) in self.imms.iter_mut().zip(other.imms) {
         *mine = mine.filter(|&value| Some(value) == theirs);
      }
      self.slots.retain(|slot, at| other.slots.get(slot) == Some(at));
   }

   fn forget(&mut self, reg: Reg) {
      self.offsets[usize::from(reg)] = None;
      self.imms[usize::from(reg)] = None;
      self.slots.retain(|&(base, _), _| base != reg);
   }
}

/// Each step's base register as an offset past the builder's first argument,
/// where known. arm64 adds a large offset to it in a register, spills the sum
/// to the frame and reloads it before each read, and steps through it with
/// pre-indexed loads. Code after a return starts from what its branches knew,
/// since an early return restores the frame base.
fn arg_bases(ix: &Index<'_>, steps: &[Step]) -> Vec<Option<isize>> {
   let mut known = Known::default();
   if let Some(arg) = ix.isa.arg(0) {
      known.offsets[usize::from(arg)] = Some(0);
   }
   let mut incoming = HashMap::<usize, Known>::new();
   let mut ended = false;
   let mut bases = Vec::with_capacity(steps.len());
   for (index, step) in steps.iter().enumerate() {
      if let Some(joined) = incoming.remove(&step.at) {
         if ended {
            known = joined;
         } else {
            known.meet(&joined);
         }
      }
      ended = false;
      bases.push(match step.op {
         Op::Load { base, .. } => known.offsets[usize::from(base)],
         _ => None,
      });

      let before = known.clone();
      let offset_of = |reg: Reg| before.offsets[usize::from(reg)];
      for reg in 0..32_u8 {
         let call = matches!(step.op, Op::Call(_)) && !flow::probes_stack(ix.isa, steps, index);
         if step.writes & 1 << reg != 0 || call && ix.isa.caller_saved() & 1 << reg != 0 {
            known.forget(reg);
         }
      }
      match (step.op, step.native) {
         (_, Native::Arm64(Insn::Other(word))) if word & 0xFFE0_FC00 == 0x8B00_0000 => {
            let [rd, rn, rm] = [0, 5, 16].map(|shift| (word >> shift & 0x1F) as Reg);
            let sum = |base: Reg, by: Reg| {
               Some(offset_of(base)? + isize::try_from(before.imms[usize::from(by)]?).ok()?)
            };
            known.offsets[usize::from(rd)] = sum(rn, rm).or_else(|| sum(rm, rn));
         },
         (Op::Imm { reg, value }, _) => known.imms[usize::from(reg)] = Some(value),
         (Op::Move { dst, src }, _) => {
            known.offsets[usize::from(dst)] = offset_of(src);
            known.imms[usize::from(dst)] = before.imms[usize::from(src)];
         },
         (Op::Offset { reg, base, offset }, _) => {
            known.offsets[usize::from(reg)] = offset_of(base).map(|at| at + offset);
         },
         (
            Op::Store {
               value: Value::Reg(value),
               base,
               offset,
               size: 8,
            },
            _,
         ) => {
            match offset_of(value) {
               Some(at) => known.slots.insert((base, offset), at),
               None => known.slots.remove(&(base, offset)),
            };
         },
         (
            Op::Load {
               reg,
               base,
               offset,
               size: 8,
            },
            _,
         ) => known.offsets[usize::from(reg)] = before.slots.get(&(base, offset)).copied(),
         (Op::Branch(target) | Op::Jump(target), _) => {
            incoming
               .entry(target)
               .and_modify(|joined| joined.meet(&before))
               .or_insert_with(|| before.clone());
            ended = matches!(step.op, Op::Jump(_));
         },
         (Op::Ret, _) => ended = true,
         _ => {},
      }
      if let Native::Arm64(Insn::Writeback { rn, imm, .. }) = step.native {
         known.offsets[usize::from(rn)] = offset_of(rn).map(|at| at + imm);
      }
   }
   bases
}

/// The last of the [`NEAR`] steps before `at` that writes `reg`.
fn last_write(steps: &[Step], at: usize, reg: u8) -> Option<&Step> {
   steps[at.saturating_sub(NEAR)..at]
      .iter()
      .rfind(|step| step.writes & 1 << reg != 0)
}

/// Turns the `je` or `b.eq` that skips the button when every role fits into a
/// jump.
fn always_skip(ix: &Index<'_>, guard: &Step) -> Found<CodePatch> {
   let site = guard.at;
   if let Native::Arm64(insn) = guard.native {
      return match insn {
         Insn::BCond { cond: 0, target } => {
            CodePatch::at(ix, site, &arm64_b(site, target)?.to_le_bytes())
         },
         _ => Err(format!("the roles button branch at {site:#x} is no b.eq")),
      };
   }
   // A `je rel32` patch writes two bytes, so they must share an aligned word
   // for a thread to run the old or the new jump whole.
   match ix.image.read(site, 2) {
      Some([0x74, _]) => CodePatch::at(ix, site, &[0xEB]),
      Some([0x0F, 0x84]) if site % 8 != 7 => CodePatch::at(ix, site, &[0x90, 0xE9]),
      _ => Err(format!("the roles button branch at {site:#x} is no patchable je")),
   }
}
