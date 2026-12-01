from pathlib import Path


class ImportForm:
    def __init__(self):
        self.selected = None

    def load(self, path):
        self.selected = Path(path)
        try:
            return self.selected.read_text(encoding="utf-8").splitlines()
        except OSError:
            self.selected = None
            raise
