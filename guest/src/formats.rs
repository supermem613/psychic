use csv::ReaderBuilder;
use quick_xml::Reader as XmlReader;
use quick_xml::events::Event;
use serde::Deserialize;
use serde_json::Value;
use yaml_rust2::{Yaml, YamlLoader};

#[derive(Deserialize)]
pub(crate) struct Request {
    pub(crate) op: String,
    pub(crate) ext: String,
    pub(crate) text: String,
    pub(crate) value: String,
    pub(crate) member: String,
    pub(crate) bytes: u64,
    pub(crate) partial: bool,
    #[serde(default)]
    pub(crate) rows: usize,
}

pub(crate) fn dispatch(_request: &Request) -> Option<String> {
    match _request.op.as_str() {
        "structure" => Some(structure_preview(_request)),
        "text" => Some(text_preview(_request)),
        "rows" => {
            let lines: Vec<_> = _request
                .text
                .lines()
                .take(_request.rows)
                .map(|line| sanitize(line, true))
                .collect();
            serde_json::to_string(&(_request.text.lines().count(), lines)).ok()
        }
        "json" => Some(json_preview(_request)),
        "csv" => Some(csv_preview(_request)),
        "diff" => Some(diff_preview(_request)),
        "literal" => Some(literal_preview(_request)),
        _ => None,
    }
}

fn partial_output(request: &Request, output: String) -> String {
    if request.partial {
        format!("(...) {output}")
    } else {
        output
    }
}

fn sanitize_plain(input: &str) -> String {
    sanitize(input, false)
}

fn sanitize(input: &str, keep_spacing: bool) -> String {
    let chars: Vec<char> = input.chars().collect();
    let mut output = String::new();
    let mut index = 0;

    while index < chars.len() {
        let ch = chars[index];
        if ch == '\u{1b}' {
            index += 1;
            if index < chars.len() && chars[index] == '[' {
                index += 1;
                while index < chars.len() {
                    let final_byte = chars[index];
                    index += 1;
                    if ('@'..='~').contains(&final_byte) {
                        break;
                    }
                }
            } else if index < chars.len() && chars[index] == ']' {
                index += 1;
                while index < chars.len() {
                    if chars[index] == '\u{7}' {
                        index += 1;
                        break;
                    }
                    if chars[index] == '\u{1b}' {
                        index += 1;
                        if index < chars.len() && chars[index] == '\\' {
                            index += 1;
                        }
                        break;
                    }
                    index += 1;
                }
            } else if index < chars.len() {
                index += 1;
            }
            continue;
        }

        if ch == '\u{009b}' {
            index += 1;
            while index < chars.len() {
                let final_byte = chars[index];
                index += 1;
                if ('@'..='~').contains(&final_byte) {
                    break;
                }
            }
            continue;
        }

        if is_bidi(ch) {
            index += 1;
            continue;
        }

        if keep_spacing && (ch == ' ' || ch == '\t') {
            output.push(' ');
        } else if ch.is_control() || ch.is_whitespace() {
            if !output.ends_with(' ') && !output.is_empty() {
                output.push(' ');
            }
        } else {
            output.push(ch);
        }
        index += 1;
    }

    if keep_spacing {
        output
    } else {
        output.trim().to_string()
    }
}

fn is_bidi(ch: char) -> bool {
    matches!(
        ch,
        '\u{061c}'
            | '\u{200e}'
            | '\u{200f}'
            | '\u{202a}'..='\u{202e}'
            | '\u{2066}'..='\u{2069}'
    )
}

fn structure_preview(request: &Request) -> String {
    let ext = request.ext.to_ascii_lowercase();
    let output = match ext.as_str() {
        ".json" => json_structure(request),
        ".csv" => csv_structure(request),
        ".xml" => xml_structure(request),
        ".yml" | ".yaml" => yaml_structure(request),
        ".ps1" => powershell_structure(request),
        _ => other_structure(request),
    };
    partial_output(request, output)
}

fn json_structure(request: &Request) -> String {
    match serde_json::from_str::<Value>(&request.text) {
        Ok(Value::Object(object)) => {
            let names: Vec<String> = object
                .keys()
                .map(|name| sanitize_plain(name))
                .filter(|name| !name.is_empty())
                .collect();
            if names.is_empty() {
                "object has no keys".to_string()
            } else {
                format!("object keys: {}", names.join(", "))
            }
        }
        Ok(Value::Array(array)) => format!("array count: {}", array.len()),
        Ok(_) => "JSON root is scalar".to_string(),
        Err(_) => "malformed data".to_string(),
    }
}

fn csv_structure(request: &Request) -> String {
    let mut reader = ReaderBuilder::new()
        .has_headers(true)
        .from_reader(request.text.as_bytes());
    match reader.headers() {
        Ok(headers) => {
            let names: Vec<String> = headers
                .iter()
                .map(sanitize_plain)
                .filter(|name| !name.is_empty())
                .collect();
            if names.is_empty() {
                "headings unavailable".to_string()
            } else {
                format!("headings: {}", names.join(", "))
            }
        }
        Err(_) => "malformed data".to_string(),
    }
}

fn xml_structure(request: &Request) -> String {
    let mut reader = XmlReader::from_str(&request.text);
    let mut buffer = Vec::new();
    let mut depth = 0_usize;
    let mut root: Option<String> = None;
    let mut children: Vec<String> = Vec::new();

    loop {
        match reader.read_event_into(&mut buffer) {
            Ok(Event::Start(_) | Event::Empty(_)) if depth == 0 && root.is_some() => {
                return "malformed data".to_string();
            }
            Ok(Event::Text(text))
                if depth == 0 && !text.as_ref().iter().all(u8::is_ascii_whitespace) =>
            {
                return "malformed data".to_string();
            }
            Ok(Event::Start(element)) => {
                let name = sanitize_plain(&String::from_utf8_lossy(element.name().as_ref()));
                if depth == 0 {
                    root = Some(name);
                } else if depth == 1 && !name.is_empty() {
                    children.push(name);
                }
                depth = depth.saturating_add(1);
            }
            Ok(Event::Empty(element)) => {
                let name = sanitize_plain(&String::from_utf8_lossy(element.name().as_ref()));
                if depth == 0 {
                    root = Some(name);
                } else if depth == 1 && !name.is_empty() {
                    children.push(name);
                }
            }
            Ok(Event::End(_)) => depth = depth.saturating_sub(1),
            Ok(Event::Eof) if depth == 0 => break,
            Ok(Event::Eof) => return "malformed data".to_string(),
            Ok(_) => {}
            Err(_) => return "malformed data".to_string(),
        }
        buffer.clear();
    }

    match root {
        Some(root) => {
            if children.is_empty() {
                format!("root: {root}")
            } else {
                format!("root: {root}; children: {}", children.join(", "))
            }
        }
        None => "malformed data".to_string(),
    }
}

fn yaml_structure(request: &Request) -> String {
    match YamlLoader::load_from_str(&request.text) {
        Ok(documents) => {
            let Some(document) = documents.first() else {
                return "malformed data".to_string();
            };
            match document {
                Yaml::Hash(mapping) => {
                    let mut names = Vec::new();
                    for (key, _) in mapping {
                        let name = match key {
                            Yaml::String(value) => sanitize_plain(value),
                            Yaml::Integer(value) => value.to_string(),
                            Yaml::Real(value) => sanitize_plain(value),
                            Yaml::Boolean(value) => value.to_string(),
                            _ => String::new(),
                        };
                        if !name.is_empty() {
                            names.push(name);
                        }
                    }
                    if names.is_empty() {
                        "top-level mapping has no keys".to_string()
                    } else {
                        format!("top-level keys: {}", names.join(", "))
                    }
                }
                _ => "top-level mapping unavailable".to_string(),
            }
        }
        Err(_) => "malformed data".to_string(),
    }
}

fn powershell_structure(request: &Request) -> String {
    // Only recognize declaration syntax. Never search inside strings or comments.
    let mut functions = Vec::new();
    let mut parameters = Vec::new();
    let mut rest = request.text.as_str();
    let mut declaration = true;
    let mut parameter_depth = 0;
    let mut expect_name = false;
    while !rest.is_empty() {
        if let Some(tail) = rest.strip_prefix("<#") {
            rest = skip_comment(tail);
            continue;
        }
        let Some(ch) = rest.chars().next() else { break };
        rest = &rest[ch.len_utf8()..];
        match ch {
            '#' => {
                rest = rest.split_once('\n').map_or("", |(_, tail)| {
                    declaration = true;
                    tail
                })
            }
            '@' if rest.starts_with(['\'', '"']) => break,
            '\'' => {
                declaration = false;
                loop {
                    let Some((_, tail)) = rest.split_once('\'') else {
                        rest = "";
                        break;
                    };
                    if let Some(more) = tail.strip_prefix('\'') {
                        rest = more;
                    } else {
                        rest = tail;
                        break;
                    }
                }
            }
            '"' | '\u{2018}' | '\u{2019}' | '\u{201c}' | '\u{201d}' | '\u{60}' => break,
            '\n' | ';' | '{' | '}' => declaration = true,
            '(' if parameter_depth > 0 => parameter_depth += 1,
            ')' if parameter_depth > 0 => parameter_depth -= 1,
            ',' if parameter_depth == 1 => expect_name = true,
            '$' if parameter_depth == 1 && expect_name => {
                let name = identifier(rest);
                if !name.is_empty() {
                    parameters.push(name);
                }
                expect_name = false;
            }
            c if c.is_whitespace() => {}
            c if declaration && c.is_ascii_alphabetic() => {
                declaration = false;
                let before = &request.text[request.text.len() - rest.len() - 1..];
                let word = identifier(before);
                rest = &before[word.len()..];
                if word.eq_ignore_ascii_case("function") && rest.starts_with(char::is_whitespace) {
                    rest = rest.trim_start();
                    let name = identifier(rest);
                    if name.is_empty() {
                        break;
                    }
                    rest = rest[name.len()..].trim_start();
                    if !rest.starts_with(['(', '{']) {
                        break;
                    }
                    functions.push(name);
                } else if !word.eq_ignore_ascii_case("param") {
                    continue;
                }
                if let Some(tail) = rest.trim_start().strip_prefix('(') {
                    rest = tail;
                    parameter_depth = 1;
                    expect_name = true;
                }
            }
            _ => declaration = false,
        }
    }

    match (functions.is_empty(), parameters.is_empty()) {
        (true, true) => other_structure(request),
        (false, true) => format!("functions: {}", functions.join(", ")),
        (true, false) => format!("parameters: {}", parameters.join(", ")),
        (false, false) => format!(
            "functions: {}; parameters: {}",
            functions.join(", "),
            parameters.join(", ")
        ),
    }
}

fn skip_comment(mut rest: &str) -> &str {
    let mut depth = 1;
    while !rest.is_empty() {
        if let Some(tail) = rest.strip_prefix("#>") {
            depth -= 1;
            if depth == 0 {
                return tail;
            }
            rest = tail;
        } else if let Some(tail) = rest.strip_prefix("<#") {
            depth += 1;
            rest = tail;
        } else {
            if let Some(c) = rest.chars().next() {
                rest = &rest[c.len_utf8()..];
            }
        }
    }
    ""
}

fn identifier(rest: &str) -> &str {
    rest.split(|c: char| !c.is_ascii_alphanumeric() && !matches!(c, '_' | '-' | ':'))
        .next()
        .unwrap_or_default()
}

fn other_structure(request: &Request) -> String {
    let line_count = request.text.lines().count();
    format!("bytes: {}; lines: {}", request.bytes, line_count)
}

fn text_preview(request: &Request) -> String {
    let first_line = request.text.lines().next().unwrap_or_default();
    let first_line = sanitize_plain(first_line);
    if request.partial {
        if first_line.is_empty() {
            "(...) first line unavailable".to_string()
        } else {
            format!("(...) first line: {first_line}")
        }
    } else if first_line.is_empty() {
        format!(
            "first line unavailable; lines: {}",
            request.text.lines().count()
        )
    } else {
        format!(
            "first line: {first_line}; lines: {}",
            request.text.lines().count()
        )
    }
}

// JSON and CSV can return either a stored value or a diagnostic with identical text.
fn read_hint(request: &Request, text: &str) -> String {
    format!("hint:{}", partial_output(request, text.to_string()))
}

fn json_preview(request: &Request) -> String {
    let value = match serde_json::from_str::<Value>(&request.text) {
        Ok(value) => value,
        Err(_) => return read_hint(request, "malformed data"),
    };

    let output = if request.member.trim().is_empty() {
        match &value {
            Value::Object(object) => {
                let names: Vec<String> = object
                    .keys()
                    .map(|name| sanitize_plain(name))
                    .filter(|name| !name.is_empty())
                    .collect();
                if names.is_empty() {
                    "object has no keys".to_string()
                } else {
                    format!("keys: {}", names.join(", "))
                }
            }
            _ => "member unavailable".to_string(),
        }
    } else {
        let mut current = &value;
        let mut found = true;
        for member in request
            .member
            .split('.')
            .map(str::trim)
            .filter(|member| !member.is_empty())
        {
            match current {
                Value::Object(object) => {
                    let mut matched = None;
                    for (key, nested) in object {
                        if key.eq_ignore_ascii_case(member) {
                            matched = Some(nested);
                            break;
                        }
                    }
                    if let Some(nested) = matched {
                        current = nested;
                    } else {
                        found = false;
                        break;
                    }
                }
                Value::Array(array) => match member.parse::<usize>() {
                    Ok(index) => {
                        if let Some(nested) = array.get(index) {
                            current = nested;
                        } else {
                            found = false;
                            break;
                        }
                    }
                    Err(_) => {
                        found = false;
                        break;
                    }
                },
                _ => {
                    found = false;
                    break;
                }
            }
        }
        if found {
            if !current.is_object() && !current.is_array() {
                return format!("data:{}", summarize_json_value(current));
            }
            summarize_json_value(current)
        } else {
            "member not found".to_string()
        }
    };

    read_hint(request, &output)
}

fn summarize_json_value(value: &Value) -> String {
    match value {
        Value::Null => "null".to_string(),
        Value::Bool(value) => value.to_string(),
        Value::Number(value) => value.to_string(),
        Value::String(value) => sanitize_plain(value),
        Value::Array(array) => format!("array count: {}", array.len()),
        Value::Object(object) => {
            let names: Vec<String> = object
                .keys()
                .map(|name| sanitize_plain(name))
                .filter(|name| !name.is_empty())
                .collect();
            if names.is_empty() {
                "object has no keys".to_string()
            } else {
                format!("object keys: {}", names.join(", "))
            }
        }
    }
}

fn csv_preview(request: &Request) -> String {
    let mut reader = ReaderBuilder::new()
        .has_headers(true)
        .from_reader(request.text.as_bytes());
    let headers = match reader.headers() {
        Ok(headers) => headers.clone(),
        Err(_) => return read_hint(request, "malformed data"),
    };
    if request.partial {
        let names: Vec<String> = headers
            .iter()
            .map(sanitize_plain)
            .filter(|name| !name.is_empty())
            .collect();
        return format!(
            "hint:(...) headings: {}",
            if names.is_empty() {
                "unavailable".to_string()
            } else {
                names.join(", ")
            }
        );
    }

    let mut records = reader.records();
    let Some(record) = records.next() else {
        return "hint:headings only".to_string();
    };
    let record = match record {
        Ok(record) => record,
        Err(_) => return "hint:malformed data".to_string(),
    };

    let mut pairs = Vec::new();
    for (index, heading) in headers.iter().enumerate() {
        let heading = sanitize_plain(heading);
        if heading.is_empty() {
            continue;
        }
        let value = record.get(index).unwrap_or("");
        let value = sanitize_plain(value);
        pairs.push(format!("{heading}: {value}"));
    }
    if pairs.is_empty() {
        "hint:no CSV fields".to_string()
    } else {
        format!("data:{}", pairs.join("; "))
    }
}

fn diff_preview(request: &Request) -> String {
    if request.partial {
        return "(...) change data unavailable".to_string();
    }
    if request.text == request.value {
        return "unchanged".to_string();
    }

    let old_lines = diff_lines(&request.text);
    let new_lines = diff_lines(&request.value);
    if old_lines == new_lines {
        return "line endings changed".to_string();
    }
    if old_lines.len() == new_lines.len() {
        let mut ranges = Vec::new();
        let mut count = 0;
        let mut i = 0;
        while i < old_lines.len() {
            if old_lines[i] == new_lines[i] {
                i += 1;
                continue;
            }
            let first = i;
            while i < old_lines.len() && old_lines[i] != new_lines[i] {
                i += 1;
            }
            count += i - first;
            ranges.push(line_range(first, i - first));
        }
        let lines = ranges.join(", ");
        return format!("changed: old lines {lines} ({count}), new lines {lines} ({count})");
    }
    let mut prefix = 0_usize;
    while prefix < old_lines.len()
        && prefix < new_lines.len()
        && old_lines[prefix] == new_lines[prefix]
    {
        prefix += 1;
    }

    let mut suffix = 0_usize;
    while suffix < old_lines.len().saturating_sub(prefix)
        && suffix < new_lines.len().saturating_sub(prefix)
        && old_lines[old_lines.len().saturating_sub(1 + suffix)]
            == new_lines[new_lines.len().saturating_sub(1 + suffix)]
    {
        suffix += 1;
    }

    let old_count = old_lines.len().saturating_sub(prefix + suffix);
    let new_count = new_lines.len().saturating_sub(prefix + suffix);
    let old_range = line_range(prefix, old_count);
    let new_range = line_range(prefix, new_count);
    format!("changed: old lines {old_range} ({old_count}), new lines {new_range} ({new_count})")
}

fn diff_lines(text: &str) -> Vec<&str> {
    if text.is_empty() {
        return Vec::new();
    }
    let mut lines: Vec<&str> = text
        .split('\n')
        .map(|line| line.strip_suffix('\r').unwrap_or(line))
        .collect();
    if text.ends_with('\n') {
        lines.pop();
    }
    lines
}

fn line_range(prefix: usize, count: usize) -> String {
    if count == 0 {
        "none".to_string()
    } else {
        let start = prefix + 1;
        let end = start + count - 1;
        format!("{start}-{end}")
    }
}

fn literal_preview(request: &Request) -> String {
    let output = sanitize_plain(&request.text);
    if output.is_empty() {
        partial_output(request, "summary unavailable".to_string())
    } else {
        partial_output(request, output)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn request(op: &str, ext: &str, text: &str) -> Request {
        Request {
            op: op.to_string(),
            ext: ext.to_string(),
            text: text.to_string(),
            value: String::new(),
            member: String::new(),
            bytes: text.len() as u64,
            partial: false,
            rows: 0,
        }
    }

    #[test]
    fn json_structure_returns_keys_without_values() {
        let request = request(
            "structure",
            ".json",
            r#"{"password":"secret","enabled":true}"#,
        );

        assert_eq!(
            dispatch(&request),
            Some("object keys: password, enabled".to_string())
        );
    }

    #[test]
    fn csv_structure_returns_headings_without_data() {
        let request = request("structure", ".csv", "name,secret\nAlice,token");

        assert_eq!(
            dispatch(&request),
            Some("headings: name, secret".to_string())
        );
    }

    #[test]
    fn rows_keep_blank_lines_and_indentation_without_terminal_controls() {
        let mut sample = request(
            "rows",
            ".txt",
            "first\r\n\r\n  third\u{1b}[31m\nnot displayed",
        );
        sample.rows = 3;
        assert_eq!(
            dispatch(&sample).as_deref(),
            Some(r#"[4,["first","","  third"]]"#)
        );
    }

    #[test]
    fn text_preview_returns_first_line_and_line_count() {
        let request = request("text", ".txt", "private first line\nsecond line");

        assert_eq!(
            dispatch(&request),
            Some("first line: private first line; lines: 2".to_string())
        );
    }

    #[test]
    fn json_member_lookup_is_case_insensitive_and_nested() {
        let mut request = request("json", ".json", r#"{"User":{"ApiKey":"safe-read"}}"#);
        request.member = "user.apikey".to_string();

        assert_eq!(dispatch(&request).as_deref(), Some("data:safe-read"));
    }

    #[test]
    fn stored_json_text_and_generated_hints_have_distinct_roles() {
        let mut request = request("json", ".json", r#"{"note":"member not found"}"#);
        request.member = "note".to_string();
        assert_eq!(dispatch(&request).as_deref(), Some("data:member not found"));
        request.member = "missing".to_string();
        assert_eq!(dispatch(&request).as_deref(), Some("hint:member not found"));
    }

    #[test]
    fn csv_preview_supports_quoted_rows() {
        let request = request("csv", ".csv", "name,note\n\"Jane, Doe\",\"top secret\"");

        assert_eq!(
            dispatch(&request),
            Some("data:name: Jane, Doe; note: top secret".to_string())
        );
    }

    #[test]
    fn diff_is_redacted_and_reports_ranges() {
        let mut request = request("diff", ".txt", "a\nb\nc");
        request.value = "a\nb2\nc".to_string();

        assert_eq!(
            dispatch(&request),
            Some("changed: old lines 2-2 (1), new lines 2-2 (1)".to_string())
        );
    }

    #[test]
    fn diff_reports_unchanged_without_line_disclosure() {
        let mut request = request("diff", ".txt", "same");
        request.value = "same".to_string();

        assert_eq!(dispatch(&request), Some("unchanged".to_string()));
    }

    #[test]
    fn partial_diff_does_not_claim_a_diff() {
        let mut request = request("diff", ".txt", "old");
        request.value = "new".to_string();
        request.partial = true;

        assert_eq!(
            dispatch(&request),
            Some("(...) change data unavailable".to_string())
        );
    }

    #[test]
    fn plain_output_removes_control_bidi_and_terminal_sequences() {
        let mut request = request("literal", "", "Visible\u{202e}rtl\u{1b}[31m\nnext");
        request.partial = true;

        assert_eq!(
            dispatch(&request),
            Some("(...) Visiblertl next".to_string())
        );
    }

    #[test]
    fn malformed_json_is_a_generic_error() {
        let request = request("json", ".json", r#"{"secret":"unterminated"#);

        assert_eq!(dispatch(&request).as_deref(), Some("hint:malformed data"));
    }

    #[test]
    fn xml_structure_uses_root_and_child_names_only() {
        let request = request(
            "structure",
            ".xml",
            r#"<!DOCTYPE note><note><to>Hidden</to><from>Hidden</from></note>"#,
        );

        assert_eq!(
            dispatch(&request),
            Some("root: note; children: to, from".to_string())
        );
    }

    #[test]
    fn yaml_structure_returns_only_top_level_keys() {
        let request = request(
            "structure",
            ".yaml",
            "name: Alice\npassword: secret\nnested:\n  key: hidden",
        );

        assert_eq!(
            dispatch(&request),
            Some("top-level keys: name, password, nested".to_string())
        );
    }

    #[test]
    fn malformed_xml_must_not_report_a_complete_root() {
        let sample = request("structure", ".xml", "<config><item>");
        assert_eq!(dispatch(&sample).as_deref(), Some("malformed data"));
    }

    #[test]
    fn script_literals_and_comments_are_not_structure() {
        let sample = request(
            "structure",
            ".ps1",
            "$s = 'function privateText($Secret)'\n<# param($NotAName) #>\nfunction Get-Real {}",
        );
        assert_eq!(dispatch(&sample).as_deref(), Some("functions: Get-Real"));
    }

    #[test]
    fn powershell_structure_has_names_without_evaluation() {
        let request = request(
            "structure",
            ".ps1",
            "function Get-Secret($Name, [string]$ApiKey) { param([int]$Count) Write-Host $Name }",
        );

        assert_eq!(
            dispatch(&request),
            Some("functions: Get-Secret; parameters: Name, ApiKey, Count".to_string())
        );
    }

    #[test]
    fn json_array_structure_reports_count_only() {
        let request = request("structure", ".json", r#"["secret","also secret"]"#);

        assert_eq!(dispatch(&request), Some("array count: 2".to_string()));
    }

    #[test]
    fn text_partial_never_claims_a_line_total() {
        let mut request = request("text", ".txt", "first\nsecond");
        request.partial = true;

        assert_eq!(
            dispatch(&request),
            Some("(...) first line: first".to_string())
        );
    }

    #[test]
    fn unknown_op_is_not_a_protocol_result() {
        let request = request("unknown", ".txt", "private");

        assert_eq!(dispatch(&request), None);
    }
}
