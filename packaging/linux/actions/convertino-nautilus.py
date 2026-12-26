"""GNOME Files and Caja: right-click files, Convertino. Needs python3-nautilus or python3-caja."""
import subprocess

try:
    from gi.repository import Nautilus as Files
except ImportError:
    from gi.repository import Caja as Files
from gi.repository import GObject


class ConvertinoMenu(GObject.GObject, Files.MenuProvider):
    # Nautilus 43 dropped the window argument that Caja still passes
    def get_file_items(self, *args):
        files = [f.get_location().get_path() for f in args[-1]]
        files = [f for f in files if f]
        if not files:
            return []
        item = Files.MenuItem(name="Convertino::Menu", label="Convertino", tip="Convert or edit with Convertino", icon="convertino")
        item.connect("activate", lambda *_: subprocess.Popen(["convertino", "menu", *files], start_new_session=True))
        return [item]

    def get_background_items(self, *args):
        return []
