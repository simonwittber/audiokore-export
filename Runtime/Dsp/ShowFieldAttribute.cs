using System;
using UnityEngine;

namespace Dffrnt.AudioKore
{
    // Draws a slider-bound float field with its editable numeric box, even though the
    // generic builder only adds one to int fields by default. Use for a float whose exact
    // value matters to type (a tempo in BPM) and where dragging the slider is imprecise.
    [AttributeUsage(AttributeTargets.Field)]
    public class ShowFieldAttribute : PropertyAttribute
    {
    }

    // Marks a bool field as its card's on/off switch: the generated card draws it as a
    // bypass-style ON/OFF button in the header (never as a plain toggle row) and hides the
    // card's controls while the card is switched off. 'offWhenTrue' sets the polarity: true
    // for a bypass-style field (the card is off when the bool is true), false for an
    // enabled-style one (the card is off when the bool is false).
    [AttributeUsage(AttributeTargets.Field)]
    public class CardSwitchAttribute : PropertyAttribute
    {
        public bool offWhenTrue;
        public CardSwitchAttribute(bool offWhenTrue = true) { this.offWhenTrue = offWhenTrue; }
    }
}
