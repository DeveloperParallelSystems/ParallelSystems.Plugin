# CPython3 Dynamo node, Manual mode only.
# IN[0]: sheet number; IN[1]: optional standalone service DLL.
# Marker preparation only: all edits stay in one transaction that rolls back.
import clr
import json
clr.AddReference('RevitAPI')
clr.AddReference('RevitServices')
from Autodesk.Revit.DB import FilteredElementCollector, ViewSheet, Transaction, TransactionStatus, BuiltInParameter
from RevitServices.Persistence import DocumentManager
from System import AppDomain, Array, Object, Int32
from System.Reflection import BindingFlags, Assembly
from System.Collections.Generic import List
from System.IO import File

doc = DocumentManager.Instance.CurrentDBDocument
flags = BindingFlags.Instance | BindingFlags.NonPublic
type_name = 'ParallelSystemsPlugin.AutoSheet.SheetLayoutService'
if len(IN) > 1 and IN[1]:
    service_type = Assembly.Load(File.ReadAllBytes(IN[1])).GetType(type_name)
else:
    service_type = next(a.GetType(type_name) for a in AppDomain.CurrentDomain.GetAssemblies()
        if a.GetName().Name.startswith('ParallelSystemsPlugin.') and a.GetType(type_name) is not None)
service = service_type.GetConstructors()[0].Invoke(Array[Object]([doc]))

def invoke(name, *args):
    return service_type.GetMethod(name, flags).Invoke(service, Array[Object](args))

def field(name, value):
    service_type.GetField(name, flags).SetValue(service, value)

def xyz(p):
    return [p.X, p.Y, p.Z]

def snapshot(view):
    arguments = Array[Object]([view, None])
    model_error = None
    try:
        service_type.GetMethod('ModelBounds', flags).Invoke(service, arguments)
    except Exception as error:
        model_error = str(error.InnerException if hasattr(error, 'InnerException') else error)
    crop = view.CropBox
    def parameter(name):
        p = view.get_Parameter(getattr(BuiltInParameter, name))
        return None if p is None else p.AsValueString()
    return {'name': view.Name, 'id': view.Id.Value, 'scale': view.Scale,
        'origin': xyz(view.Origin), 'direction': xyz(view.ViewDirection),
        'cropMin': xyz(crop.Min), 'cropMax': xyz(crop.Max),
        'cropOrigin': xyz(crop.Transform.Origin), 'cropZ': xyz(crop.Transform.BasisZ),
        'farClip': parameter('VIEWER_BOUND_FAR_CLIPPING'),
        'farOffset': parameter('VIEWER_BOUND_OFFSET_FAR'),
        'modelBoundsError': model_error,
        'models': sorted(list(arguments[1])) if arguments[1] is not None else [],
        'annotations': sorted(list(invoke('AnnotationIds', view)))}

sheet = next(s for s in FilteredElementCollector(doc).OfClass(ViewSheet) if s.SheetNumber == IN[0])
field('sheet', sheet)
targets = invoke('DiscoverTargets', True)
field('targets', targets)
marker_field = service_type.GetField('markers', flags)
marker_list = List[marker_field.FieldType.GetGenericArguments()[0]]()
for marker in invoke('DiscoverMarkers'):
    marker_list.Add(marker)
marker_field.SetValue(service, marker_list)
views = {p.Key: p.Value.GetType().GetField('View', flags).GetValue(p.Value) for p in targets}
before = {k: snapshot(v) for k, v in views.items()}
report = {'sheet': sheet.SheetNumber, 'before': before, 'stages': []}
transaction = Transaction(doc, 'Inspect marker preparation (rollback only)')
transaction.Start()
try:
    for name, args in [('MoveHiddenPlanCut', [Int32(views['left'].Scale)]),
                       ('PrepareMarkers', [Int32(views['plan'].Scale), False])]:
        entry = {'stage': name}
        try:
            invoke(name, *args)
            entry['succeeded'] = True
        except Exception as error:
            entry['error'] = str(error.InnerException if hasattr(error, 'InnerException') else error)
        entry['after'] = {k: snapshot(v) for k, v in views.items()}
        report['stages'].append(entry)
        if 'error' in entry:
            break
finally:
    report['transactionRolledBack'] = transaction.RollBack() == TransactionStatus.RolledBack
    transaction.Dispose()
after = {k: snapshot(doc.GetElement(v.Id)) for k, v in views.items()}
report['restored'] = before == after
report['afterRollback'] = after
OUT = json.dumps(report)
