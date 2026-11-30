"""Estado local de las señales ordenadas por el controlador del banco."""
import json
import math
import time
from copy import copy
from pathlib import Path

from .secuenciador import Secuenciador


def ruta_corte(path, sesion):
    return path.parent / f'arduino-corte-{sesion}.flag'


class TelemetriaArduino:
    def __init__(self, path, puerto, sesion, reloj=time.monotonic):
        self.path, self.puerto, self.sesion = Path(path), puerto, sesion
        self.reloj, self.ultimo, self.previo = reloj, float('-inf'), None
        self.referencia = None
        self.corte = ruta_corte(self.path, sesion) if puerto and sesion else None

    def cortar_centro(self, ctrl, ahora, receptor):
        if ctrl.prueba and self.referencia is None and self.corte is not None and self.corte.is_file():
            ctrl.corte_centro_desde = ahora
            sec = ctrl.secuenciador
            if sec.plan is ctrl.plan_centro:
                self.referencia = copy(sec)
                self.referencia.solicitar(sec.plan)
            else:
                self.referencia = Secuenciador(ctrl.plan_centro, ahora)
            if receptor is not None:
                receptor.suspender()
        return self.referencia is not None

    def __call__(self, ctrl):
        ahora = self.reloj()
        referencia = self.referencia
        if referencia is not None:
            referencia.tick(ahora)
        actual = (ctrl.plan_id, ctrl.fase_id, ctrl.modo.nombre, referencia.fase.fase_id if referencia else None)
        if actual == self.previo and ahora - self.ultimo < 1:
            return
        snapshot = ctrl.estado().model_dump(mode='json')
        snapshot.update(puerto=self.puerto, sesion=self.sesion, simulado=self.puerto is None,
                        modo_controlador=ctrl.modo.nombre,
                        corte_disponible=bool(self.corte and ctrl.prueba and referencia is None and ctrl.modo.conectado
                            and ctrl.secuenciador.plan is ctrl.plan_centro and ctrl.secuenciador.pendiente is None
                            and ctrl.plan_id.startswith(('OP_', 'PROP_', 'EJEMPLO_'))),
                        luces=dict(zip(ctrl.cruce.grupos, ctrl.luces)) if ctrl.luces else None)
        if referencia is not None:
            restante = ctrl.corte_centro_desde + ctrl.sin_comunicacion_s - ahora
            snapshot['corte'] = dict(restante_s=max(0, math.ceil(restante)),
                                    plan=referencia.plan.plan_id, fase=referencia.fase.fase_id,
                                    luces=dict(zip(ctrl.cruce.grupos, referencia.luces)))
        self.path.parent.mkdir(parents=True, exist_ok=True)
        tmp = self.path.with_suffix('.tmp')
        tmp.write_text(json.dumps(snapshot), encoding='utf-8')
        tmp.replace(self.path)
        self.ultimo, self.previo = ahora, actual
