#!/bin/sh
# Prints a Word document's text, one paragraph per line, so git diff can show what changed in
# the .docx files in docs/ instead of "Binary files differ". Set it up once in each clone:
#   git config diff.docx.textconv "sh tools/docx-text.sh"
file=${1:?name a Word file}

# A .docx is a zip file. Git Bash no longer has unzip, and its own tar doesn't read zip files,
# but Windows' tar does.
if command -v unzip > /dev/null; then
  xml=$(unzip -p "$file" word/document.xml)
else
  xml=$(C:/Windows/System32/tar.exe -xOf "$file" word/document.xml)
fi || {
  # An error stops git diff. No text and no error would show a changed file as unchanged.
  printf '%s\n' "docx-text.sh: can't read $file as a Word file" >&2
  exit 1
}

printf '%s' "$xml" |
  sed -e 's#</w:p>#\n#g' |
  sed -e 's/<[^>]*>//g' -e "s/&apos;/'/g" -e 's/&quot;/"/g' -e 's/&lt;/</g' -e 's/&gt;/>/g' -e 's/&amp;/\&/g'
