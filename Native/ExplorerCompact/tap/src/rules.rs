//! Layout rules read from `<data dir>\rules.txt` each time the layout is turned
//! on. One rule per line; `;` starts a comment.
//!
//! ```text
//! <selector>  <Property> = <ValueType> : <Value>    set a property
//! ?<selector>                                       log the element's properties
//! ```
//!
//! Selectors: `Type`, `#Name` or `Type#Name`. `Type` matches the full type name
//! or its last dotted segment (`TabView` matches `Microsoft.UI.Xaml.Controls.TabView`).
//! Parts joined with `>` (no spaces) must match direct parents:
//! `ScrollContentPresenter>Border>Grid` is a Grid whose parent is a Border whose
//! parent is a ScrollContentPresenter.

struct Part {
    ty: Option<String>,
    name: Option<String>,
}

impl Part {
    fn parse(s: &str) -> Part {
        let (ty, name) = match s.split_once('#') {
            Some((t, n)) => (t, Some(n)),
            None => (s, None),
        };
        Part {
            ty: (!ty.is_empty()).then(|| ty.to_string()),
            name: name.map(str::to_string),
        }
    }

    fn matches(&self, ty: &str, name: &str) -> bool {
        if let Some(n) = &self.name {
            if n != name {
                return false;
            }
        }
        if let Some(t) = &self.ty {
            let short = ty.rsplit('.').next().unwrap_or(ty);
            if t != ty && t != short {
                return false;
            }
        }
        true
    }
}

/// Element identity used for matching: (type, name).
pub type Ident<'a> = (&'a str, &'a str);

pub struct Selector {
    /// Outermost ancestor first, target element last.
    parts: Vec<Part>,
}

impl Selector {
    fn parse(s: &str) -> Selector {
        Selector { parts: s.split('>').map(Part::parse).collect() }
    }

    /// `chain[0]` is the element, `chain[1]` its parent, and so on.
    pub fn matches(&self, chain: &[Ident]) -> bool {
        if chain.len() < self.parts.len() {
            return false;
        }
        self.parts
            .iter()
            .rev()
            .zip(chain)
            .all(|(part, (ty, name))| part.matches(ty, name))
    }

    pub fn depth(&self) -> usize {
        self.parts.len()
    }
}

pub enum Action {
    Set { property: String, value_type: String, value: String },
    DumpProperties,
}

pub struct Rule {
    pub selector: Selector,
    pub action: Action,
    pub line: usize,
}

pub fn path() -> String {
    format!("{}\\rules.txt", crate::data_dir())
}

/// Value of an `@name value` option line.
pub fn option(name: &str) -> Option<String> {
    let text = std::fs::read_to_string(path()).ok()?;
    text.lines().find_map(|raw| {
        let line = raw.split(';').next()?.trim();
        let (key, value) = line.strip_prefix('@')?.split_once(char::is_whitespace)?;
        (key == name).then(|| value.trim().to_string())
    })
}

pub fn load() -> Vec<Rule> {
    let text = std::fs::read_to_string(path()).unwrap_or_default();
    let mut rules = Vec::new();
    for (i, raw) in text.lines().enumerate() {
        let line = raw.split(';').next().unwrap_or("").trim();
        if line.is_empty() || line.starts_with('@') {
            continue;
        }
        if let Some(sel) = line.strip_prefix('?') {
            rules.push(Rule { selector: Selector::parse(sel.trim()), action: Action::DumpProperties, line: i + 1 });
            continue;
        }
        let Some((sel, rest)) = line.split_once(char::is_whitespace) else {
            crate::log(&format!("rules.txt:{}: missing property", i + 1));
            continue;
        };
        let Some((prop, rest)) = rest.split_once('=') else {
            crate::log(&format!("rules.txt:{}: expected '='", i + 1));
            continue;
        };
        let Some((vt, val)) = rest.split_once(':') else {
            crate::log(&format!("rules.txt:{}: expected 'Type : Value'", i + 1));
            continue;
        };
        rules.push(Rule {
            selector: Selector::parse(sel.trim()),
            action: Action::Set {
                property: prop.trim().to_string(),
                value_type: vt.trim().to_string(),
                value: val.trim().to_string(),
            },
            line: i + 1,
        });
    }
    rules
}

#[cfg(test)]
mod tests {
    use super::*;

    fn matches(selector: &str, chain: &[Ident]) -> bool {
        Selector::parse(selector).matches(chain)
    }

    #[test]
    fn selectors() {
        let chain = [("Microsoft.UI.Xaml.Controls.Grid", "Root"), ("Microsoft.UI.Xaml.Controls.Border", ""), ("App.Header", "Top")];
        for yes in ["Grid", "#Root", "Grid#Root", "Microsoft.UI.Xaml.Controls.Grid", "Border>Grid", "Header#Top>Border>Grid#Root"] {
            assert!(matches(yes, &chain), "{yes}");
        }
        for no in ["Border", "#Top", "Grid#Other", "Controls.Grid", "Header>Grid", "Window>Header>Border>Grid"] {
            assert!(!matches(no, &chain), "{no}");
        }
    }
}
