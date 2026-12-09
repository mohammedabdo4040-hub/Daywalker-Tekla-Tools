"""Build step: GaToolsWindow.xaml = template + theme copied from MainWindow.xaml (one look for both windows)."""
import re, sys, os
here = os.path.dirname(os.path.abspath(__file__))
main = open(os.path.join(here, 'MainWindow.xaml'), encoding='utf-8').read()
tpl = open(os.path.join(here, 'GaToolsWindow.template.xaml'), encoding='utf-8').read()
style = re.search(r'  <Window\.Style>.*?</Window\.Style>\n', main, re.S).group(0)
res = re.search(r'  <Window\.Resources>.*?</Window\.Resources>\n', main, re.S).group(0)
out = tpl.replace('  <!--THEME:STYLE-->\n', style).replace('  <!--THEME:RESOURCES-->\n', res)
assert '<!--THEME' not in out
open(os.path.join(here, 'GaToolsWindow.xaml'), 'w', encoding='utf-8').write(out)
print('GaToolsWindow.xaml generated')
