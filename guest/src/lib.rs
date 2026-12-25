pub mod formats;

use formats::{Request, dispatch};
use std::cell::RefCell;

// A 512 KiB file can expand to 3 MiB when JSON-escaped, before the command fields.
const INPUT_CAPACITY: usize = 4 * 1024 * 1024;

thread_local! {
    static BUFFER: RefCell<[u8; INPUT_CAPACITY]> =
        const { RefCell::new([0_u8; INPUT_CAPACITY]) };
}

#[unsafe(no_mangle)]
pub extern "C" fn input() -> usize {
    BUFFER.with(|buffer| buffer.borrow().as_ptr() as usize)
}

#[unsafe(no_mangle)]
pub extern "C" fn preview(input_ptr: usize, len: i32) -> i32 {
    let Ok(len) = usize::try_from(len) else {
        return 0;
    };
    if input_ptr == 0 || len == 0 || len > INPUT_CAPACITY {
        return 0;
    }

    BUFFER.with(|buffer| {
        let mut buffer = buffer.borrow_mut();
        if buffer.as_ptr() as usize != input_ptr {
            return 0;
        }

        let request = match serde_json::from_slice::<Request>(&buffer[..len]) {
            Ok(request) => request,
            Err(_) => return 0,
        };
        let Some(output) = dispatch(&request) else {
            return 0;
        };
        let output = output.as_bytes();
        if output.len() > INPUT_CAPACITY {
            return 0;
        }

        buffer[..output.len()].copy_from_slice(output);
        i32::try_from(output.len()).unwrap_or_default()
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn abi_round_trips_summary_wire_contract() {
        let address = input();
        assert!(address > 0);

        let wire = br#"{"op":"structure","ext":".json","text":"{\"password\":\"secret\",\"enabled\":true}","value":"","member":"","bytes":31,"partial":false}"#;
        BUFFER.with(|buffer| buffer.borrow_mut()[..wire.len()].copy_from_slice(wire));

        let output_len = preview(address, i32::try_from(wire.len()).unwrap_or_default());
        assert!(output_len > 0);

        let output = BUFFER.with(|buffer| buffer.borrow()[..output_len as usize].to_vec());
        assert_eq!(
            String::from_utf8(output).unwrap_or_default(),
            "object keys: password, enabled"
        );
    }
}
